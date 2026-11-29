using System;
using System.Globalization;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace HereticalSolutions.BeaverDamLoader.Tests.Support
{
	/// <summary>
	/// Deterministic loopback HTTP test server (spec 11.2: automated tests never touch the
	/// public internet). It serves one in-memory payload with a selectable range behaviour
	/// so each engine acquisition mode can be exercised over a real socket.
	/// </summary>
	public sealed class LoopbackHttpServer : IDisposable
	{
		/// <summary>Server response behaviour for range requests.</summary>
		public enum EBehavior
		{
			/// <summary>HEAD advertises Content-Length; ranged GET answers 206 with a total.</summary>
			KnownSize,

			/// <summary>HEAD omits Content-Length; ranged GET answers 206 with "/*" and 416 past EOF.</summary>
			RangeDiscovery,

			/// <summary>GET answers 200 with the whole body and ignores Range, forcing the stream pipeline.</summary>
			NoRangeSupport
		}

		private const string RangeHeader = "Range";

		private const string AcceptRangesHeader = "Accept-Ranges";

		private const string ContentRangeHeader = "Content-Range";

		private readonly HttpListener listener;

		private readonly EBehavior behavior;

		private readonly CancellationTokenSource cancellation = new CancellationTokenSource();

		private readonly int latencyPerResponseMs;

		private LoopbackHttpServer(
			EBehavior behavior,
			byte[] payload,
			int port,
			string url,
			int latencyPerResponseMs)
		{
			this.behavior = behavior;

			Payload = payload;

			Url = url;

			this.latencyPerResponseMs = latencyPerResponseMs;

			listener = new HttpListener();

			listener.Prefixes.Add(string.Format(
				CultureInfo.InvariantCulture,
				"http://127.0.0.1:{0}/",
				port));
		}

		/// <summary>Absolute URL of the served payload.</summary>
		public string Url { get; }

		/// <summary>The exact bytes served for full and ranged reads.</summary>
		public byte[] Payload { get; }

		/// <summary>Starts a server on a free loopback port.</summary>
		/// <summary>
		/// Starts a server on a free loopback port. <paramref name="latencyPerResponseMs"/>
		/// throttles each response so a test has a deterministic mid-transfer window in which to
		/// pause or cancel; loopback otherwise completes before the command can land.
		/// </summary>
		public static LoopbackHttpServer Start(
			EBehavior behavior,
			int sizeBytes,
			int latencyPerResponseMs = 0)
		{
			int port = GetFreePort();

			string url = string.Format(
				CultureInfo.InvariantCulture,
				"http://127.0.0.1:{0}/payload.bin",
				port);

			var server = new LoopbackHttpServer(
				behavior,
				DeterministicPayload(sizeBytes),
				port,
				url,
				latencyPerResponseMs);

			server.listener.Start();

			_ = Task.Run(() => server.AcceptLoopAsync(server.cancellation.Token));

			return server;
		}

		/// <summary>Builds the deterministic payload pattern used by all loopback tests.</summary>
		public static byte[] DeterministicPayload(int sizeBytes)
		{
			var payload = new byte[sizeBytes];

			for (int i = 0; i < sizeBytes; i++)
				payload[i] = (byte)((i * 31) + 7);

			return payload;
		}

		/// <summary>Stops accepting and closes the listener.</summary>
		public void Dispose()
		{
			cancellation.Cancel();

			try
			{
				listener.Stop();
			}
			catch (Exception)
			{
			}

			try
			{
				listener.Close();
			}
			catch (Exception)
			{
			}

			cancellation.Dispose();
		}

		private async Task AcceptLoopAsync(CancellationToken token)
		{
			while (!token.IsCancellationRequested && listener.IsListening)
			{
				HttpListenerContext context;

				try
				{
					context = await listener.GetContextAsync().ConfigureAwait(false);
				}
				catch (Exception)
				{
					return;
				}

				_ = Task.Run(() => HandleRequest(context), token);
			}
		}

		private void HandleRequest(HttpListenerContext context)
		{
			try
			{
				bool isHead = string.Equals(
					context.Request.HttpMethod,
					"HEAD",
					StringComparison.OrdinalIgnoreCase);

				switch (behavior)
				{
					case EBehavior.KnownSize:
						ServeKnownSize(context.Request, context.Response, isHead);
						break;

					case EBehavior.RangeDiscovery:
						ServeRangeDiscovery(context.Request, context.Response, isHead);
						break;

					default:
						ServeWholeBody(context.Response, isHead);
						break;
				}
			}
			catch (Exception)
			{
				try
				{
					context.Response.Abort();
				}
				catch (Exception)
				{
				}
			}
		}

		private void ServeKnownSize(
			HttpListenerRequest request,
			HttpListenerResponse response,
			bool isHead)
		{
			response.Headers[AcceptRangesHeader] = "bytes";

			if (isHead)
			{
				response.ContentLength64 = Payload.Length;

				Close(response);

				return;
			}

			if (TryParseRange(request, out long from, out long to))
			{
				long clamped = to < 0 || to > Payload.Length - 1 ? Payload.Length - 1 : to;

				if (from < Payload.Length)
				{
					response.Headers[ContentRangeHeader] = string.Format(
						CultureInfo.InvariantCulture,
						"bytes {0}-{1}/{2}",
						from,
						clamped,
						Payload.Length);

					ServeRanged(response, from, to);

					return;
				}

				ServeRanged(response, from, to);

				return;
			}

			ServeWholeBody(response, isHead);
		}

		private void ServeRangeDiscovery(
			HttpListenerRequest request,
			HttpListenerResponse response,
			bool isHead)
		{
			response.Headers[AcceptRangesHeader] = "bytes";

			if (isHead)
			{
				// No Content-Length advertised: the client must discover the size.
				Close(response);

				return;
			}

			if (TryParseRange(request, out long from, out long to))
			{
				if (from >= Payload.Length)
				{
					ServeRanged(response, from, to);

					return;
				}

				long clamped = to < 0 || to > Payload.Length - 1 ? Payload.Length - 1 : to;

				long length = clamped - from + 1;

				response.StatusCode = (int)HttpStatusCode.PartialContent;

				// Deliberately omit the total so the client stays in discovery mode.
				response.Headers[ContentRangeHeader] = string.Format(
					CultureInfo.InvariantCulture,
					"bytes {0}-{1}/*",
					from,
					clamped);

				response.ContentLength64 = length;

				WriteRange(response, from, length);

				Close(response);

				return;
			}

			ServeWholeBody(response, isHead);
		}

		private void ServeWholeBody(HttpListenerResponse response, bool isHead)
		{
			response.StatusCode = (int)HttpStatusCode.OK;

			if (!isHead)
			{
				response.ContentLength64 = Payload.Length;

				WriteRange(response, 0, Payload.Length);
			}

			Close(response);
		}

		/// <summary>
		/// Parses range syntax only. <paramref name="to"/> comes back as -1 for an open-ended
		/// suffix, and a start past the end of the payload is reported honestly so the caller can
		/// answer 416 instead of quietly serving the whole body.
		/// </summary>
		private static bool TryParseRange(
			HttpListenerRequest request,
			out long from,
			out long to)
		{
			from = 0;

			to = -1;

			string? rangeHeader = request.Headers[RangeHeader];

			if (string.IsNullOrEmpty(rangeHeader)
				|| !rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}

			string spec = rangeHeader.Substring("bytes=".Length);

			int dash = spec.IndexOf('-');

			if (dash < 0)
				return false;

			if (!long.TryParse(
				spec.Substring(0, dash),
				NumberStyles.Integer,
				CultureInfo.InvariantCulture,
				out from))
			{
				return false;
			}

			string upper = spec.Substring(dash + 1);

			if (string.IsNullOrEmpty(upper))
				return true;

			return long.TryParse(
				upper,
				NumberStyles.Integer,
				CultureInfo.InvariantCulture,
				out to);
		}

		/// <summary>Clamps a parsed range to the payload and serves 206, or 416 past the end.</summary>
		private void ServeRanged(HttpListenerResponse response, long from, long to)
		{
			if (from >= Payload.Length)
			{
				response.StatusCode = (int)HttpStatusCode.RequestedRangeNotSatisfiable;

				response.Headers[ContentRangeHeader] = string.Format(
					CultureInfo.InvariantCulture,
					"bytes */{0}",
					Payload.Length);

				Close(response);

				return;
			}

			if (to < 0 || to > Payload.Length - 1)
				to = Payload.Length - 1;

			long length = to - from + 1;

			response.StatusCode = (int)HttpStatusCode.PartialContent;

			response.ContentLength64 = length;

			WriteRange(response, from, length);

			Close(response);
		}

		/// <summary>Body slice size for a throttled write, so a large whole-body transfer has a
		/// real mid-flight window rather than landing in one socket write.</summary>
		private const int ThrottleSliceBytes = 256 * 1024;

		private void WriteRange(HttpListenerResponse response, long from, long length)
		{
			Throttle();

			if (length <= ThrottleSliceBytes || latencyPerResponseMs <= 0)
			{
				response.OutputStream.Write(Payload, (int)from, (int)length);

				return;
			}

			long written = 0;

			while (written < length)
			{
				int slice = (int)Math.Min(ThrottleSliceBytes, length - written);

				response.OutputStream.Write(Payload, (int)from + (int)written, slice);

				written += slice;

				if (written < length)
				{
					response.OutputStream.Flush();

					Throttle();
				}
			}
		}

		private void Throttle()
		{
			if (latencyPerResponseMs <= 0)
				return;

			try
			{
				Thread.Sleep(latencyPerResponseMs);
			}
			catch (ThreadInterruptedException)
			{
			}
		}

		private static void Close(HttpListenerResponse response)
		{
			response.OutputStream.Close();
		}

		private static int GetFreePort()
		{
			var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);

			probe.Start();

			int port = ((IPEndPoint)probe.LocalEndpoint).Port;

			probe.Stop();

			return port;
		}
	}
}

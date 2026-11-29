# User guide

Beaver DamLoader is a desktop download manager for HTTP and HTTPS sources. It keeps a record of
every download you add until you deliberately remove it, and it can continue an interrupted
download from where it stopped.

The window opens at 1280×800 and can shrink to 900×600. Everything is operable from the keyboard,
and no state is communicated by colour alone: every status, filter and legend entry carries its
own text.

## 1. The catalog

The list on the left is your download history. It is restored every time you start the
application, including completed and failed entries, and nothing expires or clears on its own.

Each row shows the name, the source URL, the status, a progress bar or percentage, the byte
counter, current speed and estimated remaining time, and a compact strip of coloured cubes
representing the download's chunks.

Above the list is a search box. Search matches the name, the URL, the destination path and the
status wording, so typing `missing` or `interrupted` finds rows by state.

The filter rail on the left narrows the list, with a live count beside each label:

| Filter | Contains |
|---|---|
| All | every retained entry |
| Active | queued, probing, downloading, finalizing or verifying |
| Paused | paused in this process — still occupying its destination |
| Completed | finished **and** the file is present |
| Failed | entries whose last attempt failed |
| Missing | entries whose expected file is absent |

The sort control orders the list by recent update, name, progress, size or creation date.
Indeterminate progress and unknown size sort last. Your filter and sort choices are remembered.

Selecting a row fills the panel on the right, which has four tabs:

- **Overview** — status, progress, speed, remaining time, size, chunk counters, acquisition mode,
  artifact state, resume capability, the chunk cube map, and the action buttons.
- **Chunks** — the full chunk inspector: the coloured cube grid, its legend, the hover and focus
  read-out, and the exact chunk list.
- **Log** — the latest error summary and the full copyable diagnostic text.
- **Details** — stable identity, runtime job id, attempt count, source, destination, checkpoint
  path and state, resolved URL, engine chunk size, and the creation, update and completion times.

### What the statuses mean

| Label | Meaning |
|---|---|
| Queued | Accepted and started, waiting for the runner |
| Probing | Asking the server what it supports, and how big the file is |
| Downloading | Transferring now |
| Paused — partially downloaded | You paused it, and the runner is still alive in this session |
| Finalizing | Assembling and flushing the written data |
| Verifying | Checking the payload against the expected checksum |
| Completed | Finished and verified; the file is present |
| Completed record — file missing | It completed earlier, but the file is no longer there |
| Completed record — local data deleted | You deleted its artifacts deliberately |
| Failed | The attempt failed. The reason is in the Log tab |
| Cancelled | You cancelled it |
| Cancelled — partial data kept | You cancelled and chose to keep the partial file |
| Cancelled — local data deleted | You cancelled and chose to delete the partial file |
| Partially downloaded — resumable | Offline, with a valid checkpoint and a matching file |
| Interrupted | It was running when the application last closed, and has not been reconciled yet |
| File missing | The file should be there and is not, and you did not delete it |
| Partial file — not resumable | A partial file exists but no checkpoint was kept |
| Checkpoint unreadable | The checkpoint file cannot be read, or uses a newer format |
| Resume blocked — files differ | The checkpoint and the file disagree, so continuing is refused |
| Not resumable — stream transfer | This download came in one sequential request and cannot resume |

Two of these matter for safety. **Interrupted** is a starting point, not a promise: the
application reconciles it against the disk before offering anything. And a **File missing** entry
is reported differently depending on whether you deleted the file on purpose — deliberate deletion
never shows up as alarming file loss.

## 2. Adding a download

Press **+ New download** (or `Ctrl+N`).

1. **URL** — paste an absolute `http://` or `https://` address. Anything else is rejected before
   the application touches your disk. As you type, a filename is suggested from the URL.
2. **Destination folder** — defaults to your configured download folder. **Browse…** picks
   another.
3. **Filename** — pre-filled from the URL and cleaned of characters that are not valid in a
   filename. If nothing usable remains it falls back to `download.bin`.
4. **Expected checksum** (optional) — paste a digest and choose the algorithm. SHA-256 is the
   default. Leave it empty to skip verification. A digest that does not match the chosen algorithm
   is reported with the exact length it needs.
5. **Allow stream fallback** — when the server cannot serve ranges, permit one sequential
   whole-body request. Such a download cannot be resumed.

The composed destination path is displayed as you edit, and **Start download** stays disabled until
every field validates.

### If the file already exists

The application never silently overwrites anything. If the exact path is occupied, the dialog says
so and offers a safe name in the `name (1).ext` style; accepting it needs no further confirmation.
Choosing to overwrite instead requires you to type the exact path, and the confirm button stays
disabled until it matches character for character.

A second download to a destination that is already in progress is refused outright, so two
operations can never write the same file.

## 3. Controlling a download

The buttons in the Overview tab change with the state, and a button is only offered when it can
actually succeed. Hovering or focusing a disabled button tells you why it is unavailable.

- **Pause** stops a downloading job. Its progress is written to a checkpoint, so it can be
  continued later.
- **Resume** continues it. If the runner is still alive in this session it picks up in place; if
  the application was restarted it resumes from the checkpoint, after checking that the file and
  the checkpoint still agree.
- **Restart** runs a failed, cancelled, interrupted or artifact-missing entry again. It continues
  from a valid checkpoint when it can, and otherwise starts the file over. It is never offered for
  a completed download or a running job.
- **Cancel (keep)** stops the job and leaves the partial file and checkpoint on disk.
- **Cancel (delete)** stops the job and removes the partial file and checkpoint. Because this
  destroys progress, it asks you to type the exact path first.
- **Copy URL** (`Ctrl+L`) copies the source address for any entry that has one.

Commands are serialized per item, so pressing two buttons quickly cannot leave the entry in an
inconsistent state. Every action reports whether the engine actually acknowledged it: if it did
not, you see a failure rather than a false success.

### Simultaneous downloads

Several downloads run at once, each using the configured number of channels. There is no global
queue: entries start when you start them, and nothing retries a finished job automatically.

## 4. Chunks and progress

A ranged download is split into fixed-size chunks fetched in parallel. The cube grid shows each
chunk's state at a glance:

| Colour | State | Meaning |
|---|---|---|
| Slate blue | Pending | Not fetched yet |
| Amber | In flight | Being fetched right now |
| Phosphor green | Written | Committed to disk |
| Red | Failed | This chunk failed |
| Dim grey | Cancelled | This chunk was cancelled |

The legend beside the grid repeats these words, and the exact counts appear as text, so the map is
readable without relying on colour.

**Large maps are aggregated, never truncated.** Above 1024 visible cubes, consecutive chunks fold
into one cell, and each cell shows the most serious state it contains — failed beats in flight
beats cancelled beats pending beats written. The header states how many chunks became how many
cubes, and hovering or keyboard-focusing a cell reports its index, the chunk range it covers, its
byte interval and its exact per-state counts.

**Aggregation never hides a chunk.** The exact list below the grid has one row per chunk with its
index, inclusive byte range, length and state, and a filter by state.

Three cases have no cube map, and each says so in words rather than showing a misleading grid:

- A **stream** download is sequential and has no chunks. You get an explicit statement instead.
- A **completed** download has retired its checkpoint, so there is no map to show. The catalog is
  the only completed history.
- An **offline checkpoint** shows only written and pending. In-flight, failed and cancelled are
  live-only states and are never invented for an offline item.

Progress itself is only shown as a percentage when the size is known. A download whose size is not
yet known shows its committed byte count and an explicit "size unknown", never a fake bar. Speed
and remaining time appear only when they mean something.

## 5. Removing entries and deleting files

These are deliberately separate operations with different consequences.

**Remove from history** deletes only the catalog record. Your files and checkpoints stay on disk.
It is available for inactive entries only — a paused download still counts as active, so you must
cancel it first.

**Clear history** removes every inactive record at once, after confirming. Active and paused
entries are kept, and no file is ever deleted.

**Delete local artifacts** removes the download's own file plus its checkpoint and temporary
checkpoint fragments. It is a separate action, available only for an inactive entry, and it asks
you to type the exact path before doing anything. It never searches or deletes a directory, so
neighbouring files and folders are untouched. The record itself stays in the catalog, marked as
deliberately deleted, so the entry never later reads as mysterious file loss.

## 6. Integrity

If you supplied a checksum, the download is verified after assembly. A matching digest completes
the download normally. A mismatch fails it and removes the file, so a corrupt payload cannot be
opened by accident; the Log tab keeps the full comparison, including the expected digest.

Leaving the checksum field empty skips verification — it is not treated as an error.

## 7. Startup and recovery

By default the application **does not** start anything on its own. On launch it loads the catalog,
marks entries a previous session left running as **Interrupted**, and reconciles every row against
the disk — checking whether the file exists, how long it is, and whether the checkpoint still
matches. You then decide what to resume.

You can opt into automatic resume in Settings. Even then it only continues valid interrupted
**ranged** downloads, once, and it never auto-resumes a stream transfer, a missing file, an
unreadable checkpoint, or an inconsistent pair.

Closing the window saves state first: coalesced progress lands, resumable checkpoints are flushed,
running transfers are recorded as interrupted rather than as user pauses, and the catalog is
written before the process exits. You will see a brief "SAVING STATE…" indicator.

Reopening the application keeps the same stable identity for every entry, so a download you
started before a restart is still the same row — even though the engine's internal job id changes
between processes.

## 8. Checkpoint import

If you have `.ftxmeta` checkpoint files from another machine or an older installation, **Import**
lets you pick the folder and adopt them. Discovery is strictly non-recursive: only the folder you
choose is examined, never your whole disk, and no attempt is made to relink unrelated partial
downloads.

Importing merges into existing entries rather than duplicating them, so a download you already
have keeps its identity. The result is summarised in words: how many were found, added, merged,
and how many were skipped because they were corrupt, used a newer format, or were stream artifacts
that cannot resume.

## 9. Settings

**Settings** (`Ctrl+-`) holds:

- **Default download folder** for new downloads.
- **Startup policy** — manual (default) or automatic resume of valid interrupted ranged items.
- **Appearance** — phosphor green (default) or amber.
- **Remembered filter and sort**.
- **Transfer engine** — chunk size, channels per job, I/O buffer, attempts per chunk, retry delay
  cap, connect timeout, checkpoint write interval, default checksum algorithm, and User-Agent.
  **Reset engine to core defaults** restores the values the transfer engine itself ships.

Two things to know:

- Engine settings apply only when nothing is transferring. If a job is queued, probing,
  downloading, paused, finalizing or verifying, the values are saved and applied when the last
  transfer finishes — an active or paused runner is never disturbed.
- Turning **checkpoints off** destroys restart-resume. The settings sheet warns you in words, and
  applying it asks for confirmation, because a pause, cancel or crash then means starting the
  whole file again.

There is no whole-body timeout setting: the engine does not have one, so the application does not
invent one.

## 10. Keyboard

| Key | Action |
|---|---|
| `Tab` / `Shift+Tab` | Move between controls |
| `↑` / `↓` | Move within the catalog and filter lists |
| `←` / `→`, `↑` / `↓`, `Home` / `End` | Walk the chunk cube grid; the read-out reports the cell |
| `F5` | Reconcile every entry against the disk |
| `F7` | Focus the search box |
| `Ctrl+N` | New download |
| `Ctrl+-` | Settings |
| `Ctrl+L` | Copy the selected entry's URL |
| `Delete` | Remove the selected entry from history (with confirmation) |
| `Esc` | Cancel an open dialog |

Focus is always visible, and destructive dialogs start focused on the safe answer.

## 11. Notifications and logs

In-app notifications appear in the left rail and in the footer status line, each prefixed with
`INFO`, `OK`, `WARNING` or `ERROR` so severity is readable as text. Failures keep the full
diagnostic copyable in the Log tab.

Logs are local and size-bounded. Nothing is uploaded, and there is no crash reporting. Note that
a URL can carry identifying information in its query string, so check what you paste before sharing
an error or a URL.

## 12. Running a second copy

The catalog is opened by one copy of the application at a time. If you start a second copy while
the first is still running, the second one tells you so and closes without changing anything: the
notice names the process that already has the catalog open and the catalog's location, so you can
resolve it. Nothing is downloaded and no history entry is altered by the second copy.

If the application ever crashes, the lock is released by the operating system automatically, so the
next start opens the catalog as usual — you never have to clear a stale lock by hand.

## 13. Privacy

The catalog and settings stay in your own per-user application-data directory. No authorization
header or custom header is stored, there is no telemetry, and no cloud synchronization. The
application never scans your disk in the background: checkpoint discovery happens only when you
choose a folder.

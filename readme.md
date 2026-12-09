# File Transfer Goblin | Windows File Transfer Utility

> **Status:** Functional prototype; validate against representative data and organizational controls before operational use.  
> **Purpose:** A simple, auditable, **copy-only** GUI for approved ITR, SCTASK and other service-desk file transfers.  
> **Branding:** Generic personal utility branding; no organization affiliation is implied.

## 1. Objective

Build an easy-to-use Windows desktop application that copies files and complete directory trees between local or UNC network paths using Windows Robocopy. The application must not move, delete, purge or clean up source or destination data. It should reduce command-line mistakes, make progress visible, and produce useful evidence for ServiceNow work notes.

## 2. Target environment (confirmed)

| Component | Requirement / finding |
|---|---|
| Operating system | Windows Server 2019, version 1809, build 17763.9487 (reported) |
| Desktop | Interactive Desktop Experience available |
| Windows PowerShell | 5.1.17763.9479, Desktop edition |
| .NET Framework | **4.7.2**, registry release `461814` |
| WPF | `PresentationFramework`, `PresentationCore`, `WindowsBase` load successfully |
| Transfer engine | `robocopy.exe` available in `C:\Windows\System32` |
| Target runtime installation | **None**; use the installed .NET Framework and Windows components |
| Deployment goal | **One executable** for the GUI; separate logs are permitted |

**Recommended implementation:** C# + WPF, targeting **.NET Framework 4.7.2**. Build on a development machine if needed; the target server should not require an IDE, SDK or additional runtime. Package XAML, icons and other resources into the executable. Robocopy remains an operating-system dependency, not a bundled executable. Check organizational application-control policies before deployment.

## 3. Non-negotiable safety requirements

1. **COPY ONLY:** Never use `/MOVE`, `/MOV`, `/MIR`, `/PURGE`, or any deletion/cleanup API. Never delete source or destination files.
2. **No arbitrary command-line switches:** Build Robocopy arguments from a strict allowlist; never execute user-supplied shell commands.
3. **Source remains unchanged:** Do not intentionally modify, rename or remove source objects.
4. **Existing destination files:** Default to **skip existing files**, including changed files, until an explicit, reviewed overwrite policy is implemented. Ordinary Robocopy can overwrite files even without destructive switches. Display a clear warning and preflight summary before any overwrite-enabled operation.
5. **Destination permissions:** Default to destination inheritance. Do not copy source owner, ACLs or audit data without an approved, explicit requirement. Avoid `/COPYALL` as the default; it caused `ERROR 1314` in an earlier transfer.
6. **No privilege escalation:** Run with the interactive user's existing permissions. Report access failures rather than attempting to bypass them.
7. **Path safety:** Validate UNC/local paths, reject identical source/destination paths and dangerous overlaps (destination inside source or vice versa); warn on protected or system locations. Revalidate immediately before starting.
8. **Approvals:** Capture ticket and approval references; do not treat the presence of a reference as proof of authorization. Operators remain responsible for the relevant ITR/Risk approval process.
9. **Auditability:** Log commands (with sensitive information minimized), decisions, results and errors; never log credentials.
10. **Safe cancellation:** Stop the running Robocopy process without deleting already copied data. Clearly report that a cancelled transfer may be incomplete.

## 4. User interface requirements

Single-window, accessible WPF desktop UI with:

- **Request:** ServiceNow ticket reference (`INC`, `SCTASK`, `RITM`, etc.), optional approval reference.
- **Paths:** Source and destination text boxes supporting UNC paths; browse buttons; path validation messages.
- **Options:** Include empty folders; preserve timestamps; verification after copy; clearly labelled existing-file policy; optional approved permission-preservation mode (future).
- **Actions:** **Dry Run**, **Start Copy**, **Cancel**, **Open Log**, **Copy Work Notes**.
- **Progress:** Current file percentage and ETA, current path, files/bytes copied and skipped, elapsed time, transfer state. An *overall* percentage must only be displayed when based on a reliable pre-scan; Robocopy's built-in percentage is per file.
- **Status:** Ready, Preflight, Running, Verifying, Completed, Completed with warnings, Failed, Cancelled.
- **Activity log:** Scrollable live output, copyable error details, saved log location.
- **Appearance:** Clean Windows-native layout, restrained purple/plum accents, clear keyboard focus and readable scaling. Branding is provisional pending approval.

## 5. Core functional requirements

### 5.1 Preflight

- Check source exists and is readable; destination is reachable and writable, subject to current permissions.
- Detect path overlap and invalid inputs.
- Estimate source file count and bytes when practical; warn that scans may be slow or may encounter inaccessible items.
- Identify existing destination collisions and present a clear policy summary.
- Validate free space where available; do not claim guaranteed capacity on network shares.
- Present a dry-run preview with no writes.

### 5.2 Transfer

- Use `robocopy.exe` via `System.Diagnostics.Process`, with safe argument construction and no `cmd.exe` shell interpolation.
- Copy full directory trees including empty folders (`/E`).
- Preserve file data, attributes and timestamps (`/COPY:DAT`); preserve directory attributes and timestamps (`/DCOPY:DAT`).
- Support restartable mode (`/Z`), bounded retries (`/R:3`) and wait (`/W:5`).
- Do not assume `/COPY:DAT` protects destination content from overwrites; enforce the selected collision policy separately.
- Run asynchronously so the UI remains responsive; stream stdout/stderr to the activity log.
- Handle cancellation, connectivity interruptions and partial transfers explicitly.
- Interpret Robocopy exit codes as a bitmask: `0` to `7` may include non-fatal differences/warnings; `>= 8` indicates at least one failure. Preserve the full code and summary.

**Illustrative Robocopy baseline (not the complete enforced overwrite policy):**

```cmd
robocopy "\\SOURCE_SERVER\SHARE\FOLDER" "\\DEST_SERVER\SHARE\FOLDER" /E /COPY:DAT /DCOPY:DAT /Z /R:3 /W:5 /ETA
```

For a strictly non-overwriting default, the implementation must add and test the appropriate skip-existing behavior (for example `/XC /XN /XO` together, with careful handling of same-file cases) and verify it against test fixtures. Do not expose an unrestricted flags textbox.

### 5.3 Verification

- Record transfer summary and inspect Robocopy failures.
- Offer a post-copy comparison of expected and destination file paths, sizes and timestamps.
- Optional SHA-256 verification for transferred files, with explicit warning that hashing large trees increases runtime and I/O.
- Distinguish **metadata comparison** from **content/hash verification** in the UI and audit report.
- Never mark a transfer fully verified solely because the copy process exited with code `0`.

### 5.4 Logging and ServiceNow notes

- Write timestamped logs to a configurable, access-controlled folder, defaulting to an appropriate user-writable location.
- Include ticket reference, start/end times, source/destination, selected policy, Robocopy exit code, totals, failures, verification method and outcome.
- Generate a concise, paste-ready work note with no invented approvals or verification claims.
- Protect logs because paths, ticket references and filenames may be confidential; define retention and access controls before production rollout.

## 6. Architecture

| Layer | Implementation |
|---|---|
| Presentation | WPF/XAML embedded as compiled resources |
| Application logic | C# targeting .NET Framework 4.7.2 |
| Transfer adapter | `System.Diagnostics.Process` invoking built-in Robocopy |
| Validation | Path and collision-policy validation services |
| Verification | .NET file enumeration, metadata comparison, optional SHA-256 |
| Audit | Structured in-memory result + text logs + work-note formatter |
| Packaging | One `.exe` plus external log files |

Keep the GUI separate from transfer logic in source code, even though the release artifact is one executable. Avoid third-party runtime dependencies where possible.

## 7. MVP acceptance criteria

- [ ] One executable launches on the confirmed Server 2019 desktop without additional runtime installation.
- [ ] Source/destination and ticket reference can be entered and validated.
- [ ] Dry run lists proposed operations without writing data.
- [ ] Copy reproduces nested and empty folders, preserving file timestamps.
- [ ] No source file is changed or deleted.
- [ ] No destination file is deleted.
- [ ] Default mode does not overwrite existing destination files.
- [ ] Copying with insufficient security privileges reports an understandable error; no silent escalation.
- [ ] Live activity and per-file progress remain responsive during large transfers.
- [ ] Cancellation stops further copying and accurately reports partial completion.
- [ ] Transfer results and optional verification are written to a log.
- [ ] Copy Work Notes produces an accurate ServiceNow-ready summary.
- [ ] Test with spaces, `$` in UNC share names, long paths, inaccessible files, disconnected shares and destination collisions.

## 8. Development roadmap

1. **UI and copy engine:** WPF window with inputs, validation, dry-run, copy, cancellation and logging.
2. **Preflight and dry run:** Safe path validation, collision preview and Robocopy `/L` integration.
3. **Copy engine:** Async process execution, fixed allowlisted switches, output capture and cancellation.
4. **Progress and verification:** Per-file progress, totals, metadata comparison and optional hashes.
5. **Audit and packaging:** ServiceNow work notes, log handling, embedded resources and one-file release build.
6. **Controlled testing:** Test fixtures and security review before any live client-data transfers.

## 9. Out of scope for MVP

- Moving, deleting, mirroring or purging files.
- Changing permissions, taking ownership or bypassing access controls.
- Automatic ServiceNow updates or automated approval decisions.
- Scheduled/background transfers without an interactive operator.
- Cloud-to-cloud or API-based transfers.

## 10. Open design decisions

- Should overwrite support ever be enabled, and if so, who may approve it?
- Where should logs be stored and how long retained?
- Should a completed transfer require full hashes or only metadata checks?
- Will build tooling be available on a separate development workstation?

---

**Working principle:** *The goblin transports files. It does not consume them.*

## 11. Current WPF implementation

The solution contains a native WPF application in `src\FileTransferGoblin`, targeting .NET Framework 4.7.2. It provides folder browsing, request fields, path-overlap checks, dry run, copy, cancellation, activity logging, and work-note copying.

The current copy command is assembled from a fixed set of arguments; it does not accept arbitrary switches or invoke `cmd.exe`. A copy requires a successful dry run using the same ticket, paths and options. It uses `/XC /XN /XO` to skip existing files, `/XJ` to avoid traversing junctions, `/E` or `/S` for folder handling, and `/COPY:DAT /DCOPY:DAT` by default to preserve file and directory timestamps. If timestamp preservation is unchecked, it uses `/COPY:DA /DCOPY:DA`. Dry run adds `/L`. Selected source/destination paths that pass through a junction or symbolic link are rejected; reparse points inside the source tree are skipped and excluded from verification. Metadata verification compares relative file paths and sizes, plus timestamps when selected. It is not content/hash verification. The disabled permissions option is intentionally not implemented.

Logs are currently written under the interactive user's Local AppData folder (`FileTransferGoblin\Logs`). A dry run does not write transfer files, but it does create a log. The app cannot prove destination write access without attempting a write, so it reports actual Robocopy access errors instead. Metadata verification is cancellable, but comprehensive progress parsing, log location configuration, retention controls, and controlled production testing remain follow-up work. The app has no AI or external service integration; its branding is generic.

Build on a development workstation with the .NET desktop build tools and .NET Framework 4.7.2 targeting pack. The target server needs no separate application runtime installation if .NET Framework 4.7.2 and Windows Robocopy are already available; those OS components are runtime requirements, not bundled dependencies. The confirmed target environment in this document reports both as present.

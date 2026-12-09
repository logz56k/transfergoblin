## Problem and approach

Refine the existing native WPF prototype into a stable, analyst-friendly copy-only utility that matches the supplied UI while preserving its copy-only safety model.

The implementation will keep the .NET Framework 4.7.2/WPF architecture and Robocopy process boundary, separate UI feedback from transfer logic where practical, and validate every copy operation end to end. The work will prioritize safe operation, clear preflight feedback, responsive progress, accurate audit notes, and controlled testing.

## Planned work

1. Establish and preserve a clean baseline
   - Inspect the solution and current build configuration.
   - Identify current build, runtime, packaging, and test constraints.
   - Make no unrelated repository changes.

2. Improve preflight and input usability
   - Add clear inline/accessible path and ticket feedback.
   - Revalidate source, destination, overlap, reparse points, options, and approval fields immediately before execution.
   - Prevent stale dry-run approvals after any relevant field or option changes.
   - Make protected/system and overwrite/collision warnings concise and reviewable.

3. Polish the WPF window
   - Tighten spacing, keyboard navigation, focus states, status presentation, and readable scaling.
   - Keep the supplied restrained purple/plum style and native Windows layout.
   - Expose enough live detail for tier 1.5 analysts without exposing arbitrary Robocopy switches.

4. Harden Robocopy execution
   - Preserve the fixed allowlist and copy-only switch set.
   - Continue enforcing skip-existing behavior and prohibited switches.
   - Improve cancellation behavior and ensure exit codes, partial completion, and errors are unambiguous.
   - Stream output safely and avoid UI thread blocking.

5. Improve progress and results
   - Parse reliable Robocopy summary fields and per-file progress where practical.
   - Avoid presenting an overall percentage unless it is grounded in a pre-scan or comparable reliable data.
   - Distinguish copied, skipped, failed, elapsed, and verification states accurately.
   - Keep metadata verification clearly labelled as non-content verification.

6. Strengthen audit and recovery
   - Ensure logs capture request, decisions, command, result, verification, cancellation, and exceptions.
   - Generate conservative ServiceNow work notes that never claim unverified success or authorization.
   - Verify clipboard/log actions fail clearly and keep the saved-log location visible.

7. Add and run focused verification
   - Add the smallest practical testable separation for path, argument, exit-code, overlap, and verification logic.
   - Test local fixture copies, nested/empty folders, collisions, timestamps, cancellation, and inaccessible paths.
   - Run a Release build and document only actual results observed in this environment.

## Acceptance focus

- One executable remains the deployment target and starts on the confirmed runtime.
- Only copy-safe operations are possible.
- Existing destination files are never overwritten by default.
- Dry run is required and remains valid only for unchanged request/options.
- Operators receive clear preflight, running, completed, warning, failed, and cancelled states.
- Verification and work notes accurately reflect what was and was not checked.

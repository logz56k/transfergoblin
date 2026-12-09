using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Shell;
using Forms = System.Windows.Forms;

namespace FileTransferGoblin
{
    public partial class MainWindow : Window
    {
        private readonly object _logLock = new object();
        private CancellationTokenSource _cancellation;
        private StreamWriter _logWriter;
        private string _currentLogPath;
        private string _lastWorkNote;
        private string _lastDryRunRequestKey;
        private bool _isBusy;

        public MainWindow()
        {
            InitializeComponent();
        }

        private async void DryRun_Click(object sender, RoutedEventArgs e)
        {
            await RunOperationAsync(true);
        }

        private async void StartCopy_Click(object sender, RoutedEventArgs e)
        {
            await RunOperationAsync(false);
        }

        private async Task RunOperationAsync(bool dryRun)
        {
            if (_isBusy)
            {
                return;
            }
            if (dryRun)
            {
                _lastDryRunRequestKey = null;
            }

            string source;
            string destination;
            List<string> warnings;
            string validationError;

            if (!TryValidateRequest(out source, out destination, out warnings, out validationError))
            {
                SetStatus("Preflight failed");
                AddLogLine("Preflight failed: " + validationError);
                MessageBox.Show(this, validationError, "Check transfer details", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!dryRun &&
                !String.Equals(_lastDryRunRequestKey, CreateRequestKey(source, destination), StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Dry run required");
                MessageBox.Show(
                    this,
                    "Run a successful dry run with the current ticket, paths and options before starting the copy.",
                    "Dry run required",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (warnings.Count > 0 &&
                MessageBox.Show(
                    this,
                    String.Join(Environment.NewLine, warnings) + Environment.NewLine + Environment.NewLine + "Continue?",
                    "Review path warnings",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                SetStatus("Preflight cancelled");
                return;
            }

            if (!dryRun)
            {
                string message =
                    "This will copy from:\n" + source +
                    "\n\nto:\n" + destination +
                    "\n\nExisting destination files will be skipped, including changed files. " +
                    "No source or destination files will be deleted. " +
                    "The approval reference is recorded only; it is not authorization.\n\nStart the copy?";

                if (MessageBox.Show(this, message, "Confirm copy-only transfer", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    SetStatus("Copy cancelled before start");
                    return;
                }
                _lastDryRunRequestKey = null;
            }

            try
            {
                StartNewLog(dryRun ? "Dry run" : "Copy");
            }
            catch (IOException ex)
            {
                ShowOperationError("Could not create the transfer log", ex);
                return;
            }
            catch (UnauthorizedAccessException ex)
            {
                ShowOperationError("Could not create the transfer log", ex);
                return;
            }

            _isBusy = true;
            _cancellation = new CancellationTokenSource();
            SetBusy(true);
            ProgressBar.IsIndeterminate = true;
            SetStatus(dryRun ? "Preflight — dry run" : "Running — overall progress not estimated");
            _lastWorkNote = null;

            AddLogLine("Ticket: " + TicketTextBox.Text.Trim());
            if (!String.IsNullOrWhiteSpace(ApprovalTextBox.Text))
            {
                AddLogLine("Approval reference (operator-provided): " + ApprovalTextBox.Text.Trim());
            }
            AddLogLine("Source: " + source);
            AddLogLine("Destination: " + destination);
            AddLogLine("Existing-file policy: skip all existing destination files.");
            AddLogLine("Include empty folders: " + (IncludeEmptyFoldersCheckBox.IsChecked == true ? "yes" : "no") + ".");
            AddLogLine("Preserve timestamps: " + (PreserveTimestampsCheckBox.IsChecked == true ? "yes" : "no") + ".");
            AddLogLine("Metadata verification after copy: " + (VerifyCheckBox.IsChecked == true ? "yes" : "no") + ".");
            AddLogLine("Permissions: destination inheritance; source permissions are not copied.");
            AddLogLine("Robocopy uses a fixed copy-only argument set; no user-supplied switches are accepted.");
            AddLogLine("Dry run uses Robocopy /L and does not copy files. Log files are stored separately.");
            AddLogLine("Destination write access is not proven by a dry run; any access failure will be reported.");
            foreach (string warning in warnings)
            {
                AddLogLine("Warning: " + warning);
            }

            int exitCode = -1;
            bool canceled = false;
            bool verificationHasDifferences = false;
            string verificationNote = "Not requested.";

            try
            {
                ProcessResult result = await RunRobocopyAsync(source, destination, dryRun, _cancellation.Token);
                CancelButton.IsEnabled = false;
                exitCode = result.ExitCode;
                canceled = result.Cancelled;
                AddLogLine("Robocopy exit code: " + exitCode);
                _lastDryRunRequestKey = dryRun && !canceled && exitCode < 8
                    ? CreateRequestKey(source, destination)
                    : null;

                if (canceled)
                {
                    SetStatus("Cancelled — copied data may be incomplete");
                    _lastWorkNote = CreateWorkNote(dryRun, "Cancelled — partial transfer is possible", exitCode, "Not completed.");
                    return;
                }

                if (!dryRun && VerifyCheckBox.IsChecked == true)
                {
                    SetStatus("Verifying — metadata comparison");
                    bool preserveTimestamps = PreserveTimestampsCheckBox.IsChecked == true;
                    AddLogLine(preserveTimestamps
                        ? "Verification: comparing relative paths, file sizes and last-write timestamps (not file hashes)."
                        : "Verification: comparing relative paths and file sizes; timestamps are not compared (not file hashes).");
                    VerificationResult verification = await Task.Run(
                        () => CompareMetadata(source, destination, preserveTimestamps, _cancellation.Token));
                    verificationNote = verification.ToSummary();
                    verificationHasDifferences = verification.HasIssues;
                    AddLogLine("Verification result: " + verificationNote);
                }
                else if (dryRun)
                {
                    verificationNote = "Not applicable to a dry run.";
                }
                else
                {
                    verificationNote = "Not requested.";
                }

                bool robocopyFailed = exitCode >= 8;
                bool completedWithWarnings = robocopyFailed ||
                                             (exitCode & 6) != 0 ||
                                             verificationHasDifferences;

                string outcome;
                if (dryRun)
                {
                    if (robocopyFailed)
                    {
                        outcome = "Dry run reported failures";
                        SetStatus("Dry run reported failures");
                    }
                    else if (completedWithWarnings)
                    {
                        outcome = "Dry run completed with warnings; no transfer files were written";
                        SetStatus("Dry run completed with warnings");
                    }
                    else
                    {
                        outcome = "Dry run completed; no transfer files were written";
                        SetStatus("Dry run completed");
                    }
                }
                else if (robocopyFailed)
                {
                    outcome = "Failed — Robocopy reported one or more failures";
                    SetStatus("Failed — review log");
                }
                else if (completedWithWarnings)
                {
                    outcome = "Completed with warnings";
                    SetStatus("Completed with warnings");
                }
                else
                {
                    outcome = "Completed";
                    SetStatus("Completed");
                }

                _lastWorkNote = CreateWorkNote(dryRun, outcome, exitCode, verificationNote);
                AddLogLine("Outcome: " + outcome);
                AddLogLine("Work-note text is available through Copy work notes.");
            }
            catch (OperationCanceledException)
            {
                AddLogLine("Metadata verification was cancelled. The copy process had already exited; copied files remain.");
                SetStatus("Cancelled — verification incomplete");
                _lastWorkNote = CreateWorkNote(
                    false,
                    "Copy completed; metadata verification cancelled",
                    exitCode,
                    "Cancelled by operator before completion.");
            }
            catch (Win32Exception ex)
            {
                ShowOperationError("Could not start or control Robocopy", ex);
                _lastWorkNote = CreateWorkNote(dryRun, "Failed before completion", exitCode, verificationNote);
            }
            catch (IOException ex)
            {
                ShowOperationError("A file or network I/O error interrupted the operation", ex);
                _lastWorkNote = CreateWorkNote(dryRun, "Failed before completion", exitCode, verificationNote);
            }
            catch (UnauthorizedAccessException ex)
            {
                ShowOperationError("Access was denied; no privilege escalation was attempted", ex);
                _lastWorkNote = CreateWorkNote(dryRun, "Failed before completion", exitCode, verificationNote);
            }
            catch (InvalidOperationException ex)
            {
                ShowOperationError("The operation could not continue", ex);
                _lastWorkNote = CreateWorkNote(dryRun, "Failed before completion", exitCode, verificationNote);
            }
            catch (ArgumentException ex)
            {
                ShowOperationError("The transfer request contains an invalid argument", ex);
                _lastWorkNote = CreateWorkNote(dryRun, "Failed before completion", exitCode, verificationNote);
            }
            catch (System.Security.SecurityException ex)
            {
                ShowOperationError("The current user does not have the required access", ex);
                _lastWorkNote = CreateWorkNote(dryRun, "Failed before completion", exitCode, verificationNote);
            }
            finally
            {
                ProgressBar.IsIndeterminate = false;
                _isBusy = false;
                SetBusy(false);
                AddLogLine("Ended: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
                _cancellation.Dispose();
                _cancellation = null;
                CloseLogWriter();
            }
        }

        private bool TryValidateRequest(
            out string source,
            out string destination,
            out List<string> warnings,
            out string error)
        {
            source = null;
            destination = null;
            warnings = new List<string>();
            error = null;

            string ticket = TicketTextBox.Text.Trim();
            if (ticket.Length == 0 || ticket.Length > 64)
            {
                error = "Enter a ticket reference of 1 to 64 characters.";
                return false;
            }

            if (ticket.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                ticket.IndexOf('\r') >= 0 ||
                ticket.IndexOf('\n') >= 0)
            {
                error = "The ticket reference contains invalid characters.";
                return false;
            }

            string approval = ApprovalTextBox.Text.Trim();
            if (approval.Length > 128)
            {
                error = "The approval reference cannot exceed 128 characters.";
                return false;
            }
            foreach (char character in approval)
            {
                if (Char.IsControl(character))
                {
                    error = "The approval reference contains invalid control characters.";
                    return false;
                }
            }

            string rawSource = SourceTextBox.Text.Trim();
            string rawDestination = DestinationTextBox.Text.Trim();
            if (rawSource.Length == 0 || rawDestination.Length == 0)
            {
                error = "Enter both a source folder and a destination folder.";
                return false;
            }
            if (!Path.IsPathRooted(rawSource) || !Path.IsPathRooted(rawDestination))
            {
                error = "Use absolute local paths or UNC paths; relative paths are not accepted.";
                return false;
            }
            if (rawSource.StartsWith("\\\\.\\", StringComparison.OrdinalIgnoreCase) ||
                rawDestination.StartsWith("\\\\.\\", StringComparison.OrdinalIgnoreCase))
            {
                error = "Windows device namespace paths are not supported.";
                return false;
            }

            try
            {
                source = NormalizePath(rawSource);
                destination = NormalizePath(rawDestination);
            }
            catch (ArgumentException ex)
            {
                error = "A path is invalid: " + ex.Message;
                return false;
            }
            catch (NotSupportedException ex)
            {
                error = "A path is not supported: " + ex.Message;
                return false;
            }
            catch (PathTooLongException ex)
            {
                error = "A path is too long: " + ex.Message;
                return false;
            }

            if (!Directory.Exists(source))
            {
                error = "The source folder does not exist or is not accessible.";
                return false;
            }

            if (File.Exists(destination))
            {
                error = "The destination path names a file, not a folder.";
                return false;
            }

            if (!Directory.Exists(destination))
            {
                string parent = Path.GetDirectoryName(destination);
                if (String.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                {
                    error = "The destination folder and its parent must exist or be reachable.";
                    return false;
                }
            }

            try
            {
                string reparsePoint = FindReparsePointInPath(source) ?? FindReparsePointInPath(destination);
                if (!String.IsNullOrEmpty(reparsePoint))
                {
                    error = "Source and destination paths cannot pass through a junction or symbolic link: " + reparsePoint;
                    return false;
                }
            }
            catch (UnauthorizedAccessException)
            {
                error = "The current user cannot validate the selected path components.";
                return false;
            }
            catch (IOException ex)
            {
                error = "The selected path components could not be validated: " + ex.Message;
                return false;
            }
            catch (System.Security.SecurityException ex)
            {
                error = "The selected path components could not be validated: " + ex.Message;
                return false;
            }

            if (IsSameOrChild(source, destination) || IsSameOrChild(destination, source))
            {
                error = "Source and destination cannot be identical or nested inside one another.";
                return false;
            }

            try
            {
                using (IEnumerator<string> entries = Directory.EnumerateFileSystemEntries(source).GetEnumerator())
                {
                    entries.MoveNext();
                }
            }
            catch (UnauthorizedAccessException)
            {
                error = "The current user cannot read the source folder.";
                return false;
            }
            catch (IOException ex)
            {
                error = "The source folder could not be read: " + ex.Message;
                return false;
            }
            catch (System.Security.SecurityException ex)
            {
                error = "The current user cannot read the source folder: " + ex.Message;
                return false;
            }

            AddProtectedPathWarning(source, warnings);
            AddProtectedPathWarning(destination, warnings);
            if (IsVolumeOrShareRoot(destination))
            {
                warnings.Add("The destination is a volume or share root; review the target carefully.");
            }

            return true;
        }

        private static string NormalizePath(string path)
        {
            string fullPath = Path.GetFullPath(path);
            string root = Path.GetPathRoot(fullPath);
            if (String.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase))
            {
                return fullPath;
            }

            return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static string FindReparsePointInPath(string path)
        {
            string root = Path.GetPathRoot(path);
            string current = root;
            if (Directory.Exists(current) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                return current;
            }

            string remainder = path.Substring(root.Length);
            string[] components = remainder.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            foreach (string component in components)
            {
                current = Path.Combine(current, component);
                if (!Directory.Exists(current))
                {
                    break;
                }

                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    return current;
                }
            }

            return null;
        }

        private string CreateRequestKey(string source, string destination)
        {
            StringBuilder key = new StringBuilder();
            AppendKeyPart(key, TicketTextBox.Text.Trim());
            AppendKeyPart(key, ApprovalTextBox.Text.Trim());
            AppendKeyPart(key, source);
            AppendKeyPart(key, destination);
            AppendKeyPart(key, (IncludeEmptyFoldersCheckBox.IsChecked == true).ToString());
            AppendKeyPart(key, (PreserveTimestampsCheckBox.IsChecked == true).ToString());
            AppendKeyPart(key, (VerifyCheckBox.IsChecked == true).ToString());
            return key.ToString();
        }

        private static void AppendKeyPart(StringBuilder key, string value)
        {
            key.Append(value.Length).Append(':').Append(value);
        }

        private static bool IsSameOrChild(string parent, string candidate)
        {
            if (String.Equals(parent, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            string prefix = parent.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? parent
                : parent + Path.DirectorySeparatorChar;
            return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsVolumeOrShareRoot(string path)
        {
            return String.Equals(path, Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase);
        }

        private static void AddProtectedPathWarning(string path, ICollection<string> warnings)
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            if ((!String.IsNullOrEmpty(windows) && IsSameOrChild(NormalizePath(windows), path)) ||
                (!String.IsNullOrEmpty(programFiles) && IsSameOrChild(NormalizePath(programFiles), path)) ||
                (!String.IsNullOrEmpty(programFilesX86) && IsSameOrChild(NormalizePath(programFilesX86), path)))
            {
                warnings.Add("A selected path is within a protected/system location: " + path);
            }
        }

        private async Task<ProcessResult> RunRobocopyAsync(
            string source,
            string destination,
            bool dryRun,
            CancellationToken cancellationToken)
        {
            string robocopy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "robocopy.exe");
            if (!File.Exists(robocopy))
            {
                throw new FileNotFoundException("Robocopy was not found in the Windows system directory.", robocopy);
            }

            ProcessStartInfo startInfo = new ProcessStartInfo
            {
                FileName = robocopy,
                Arguments = BuildArguments(source, destination, dryRun),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Default,
                StandardErrorEncoding = Encoding.Default,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System)
            };

            using (Process process = new Process())
            {
                process.StartInfo = startInfo;
                if (!process.Start())
                {
                    throw new InvalidOperationException("Windows did not start Robocopy.");
                }

                AddLogLine("Robocopy started using the fixed " + (dryRun ? "dry-run" : "copy") + " preset.");
                Task outputTask = ReadOutputAsync(process.StandardOutput, "OUT");
                Task errorTask = ReadOutputAsync(process.StandardError, "ERR");
                Task waitTask = Task.Run(() => process.WaitForExit());
                Task cancellationTask = Task.Delay(Timeout.Infinite, cancellationToken);
                Task completedTask = await Task.WhenAny(waitTask, cancellationTask);
                bool cancelled = completedTask != waitTask &&
                                 !waitTask.IsCompleted &&
                                 cancellationToken.IsCancellationRequested;

                if (cancelled)
                {
                    AddLogLine("Cancellation requested. Stopping Robocopy; already-copied data will remain.");
                    try
                    {
                        if (!process.HasExited)
                        {
                            process.Kill();
                        }
                    }
                    catch (InvalidOperationException ex)
                    {
                        AddLogLine("Cancellation detail: " + ex.Message);
                    }
                    catch (Win32Exception ex)
                    {
                        AddLogLine("Robocopy could not be stopped: " + ex.Message);
                        throw;
                    }

                    await waitTask;
                }
                else
                {
                    await waitTask;
                }

                await Task.WhenAll(outputTask, errorTask);
                return new ProcessResult(process.ExitCode, cancelled);
            }
        }

        private string BuildArguments(string source, string destination, bool dryRun)
        {
            StringBuilder arguments = new StringBuilder();
            arguments.Append(QuoteArgument(source)).Append(' ');
            arguments.Append(QuoteArgument(destination));
            arguments.Append(IncludeEmptyFoldersCheckBox.IsChecked == true ? " /E" : " /S");
            arguments.Append(PreserveTimestampsCheckBox.IsChecked == true
                ? " /COPY:DAT /DCOPY:DAT"
                : " /COPY:DA /DCOPY:DA");
            arguments.Append(" /Z /R:3 /W:5 /ETA /XC /XN /XO /XJ");
            if (dryRun)
            {
                arguments.Append(" /L");
            }

            return arguments.ToString();
        }

        private static string QuoteArgument(string value)
        {
            StringBuilder quoted = new StringBuilder();
            quoted.Append('"');
            int backslashes = 0;

            foreach (char character in value)
            {
                if (character == '\\')
                {
                    backslashes++;
                }
                else if (character == '"')
                {
                    quoted.Append('\\', (backslashes * 2) + 1);
                    quoted.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        quoted.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    quoted.Append(character);
                }
            }

            if (backslashes > 0)
            {
                quoted.Append('\\', backslashes * 2);
            }
            quoted.Append('"');
            return quoted.ToString();
        }

        private async Task ReadOutputAsync(StreamReader reader, string streamName)
        {
            string line;
            while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                if (line.Length > 0)
                {
                    AddLogLine("[" + streamName + "] " + line);
                }
            }
        }

        private static VerificationResult CompareMetadata(
            string source,
            string destination,
            bool compareTimestamps,
            CancellationToken cancellationToken)
        {
            VerificationResult result = new VerificationResult();
            string sourcePrefix = source.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? source
                : source + Path.DirectorySeparatorChar;
            Stack<string> directories = new Stack<string>();
            directories.Push(source);

            while (directories.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string currentDirectory = directories.Pop();
                foreach (string sourceFile in Directory.EnumerateFiles(currentDirectory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((File.GetAttributes(sourceFile) & FileAttributes.ReparsePoint) != 0)
                    {
                        result.UnverifiedReparsePoints++;
                        continue;
                    }

                    result.CheckedFiles++;
                    string relativePath = sourceFile.Substring(sourcePrefix.Length);
                    string destinationFile = Path.Combine(destination, relativePath);
                    if (!File.Exists(destinationFile))
                    {
                        result.MissingFiles++;
                        continue;
                    }

                    FileInfo sourceInfo = new FileInfo(sourceFile);
                    FileInfo destinationInfo = new FileInfo(destinationFile);
                    if (sourceInfo.Length != destinationInfo.Length ||
                        (compareTimestamps && sourceInfo.LastWriteTimeUtc != destinationInfo.LastWriteTimeUtc))
                    {
                        result.MetadataMismatches++;
                    }
                }

                foreach (string childDirectory in Directory.EnumerateDirectories(currentDirectory))
                {
                    if ((File.GetAttributes(childDirectory) & FileAttributes.ReparsePoint) != 0)
                    {
                        result.UnverifiedReparsePoints++;
                    }
                    else
                    {
                        directories.Push(childDirectory);
                    }
                }
            }

            return result;
        }

        private string CreateWorkNote(bool dryRun, string outcome, int exitCode, string verification)
        {
            StringBuilder note = new StringBuilder();
            note.Append(dryRun ? "File transfer dry run" : "File transfer");
            note.Append(" for ").Append(TicketTextBox.Text.Trim()).Append(": ").Append(outcome).Append('.');
            note.Append("\nSource: ").Append(SourceTextBox.Text.Trim());
            note.Append("\nDestination: ").Append(DestinationTextBox.Text.Trim());
            note.Append("\nExisting destination files: skipped.");
            note.Append("\nTimestamps preserved: ").Append(PreserveTimestampsCheckBox.IsChecked == true ? "yes" : "no");
            if (!String.IsNullOrWhiteSpace(ApprovalTextBox.Text))
            {
                note.Append("\nApproval reference recorded: ").Append(ApprovalTextBox.Text.Trim());
                note.Append(" (not independently validated).");
            }
            note.Append("\nRobocopy exit code: ");
            note.Append(exitCode < 0 ? "not available (process did not return an exit code)" : exitCode.ToString());
            note.Append("\nVerification: ").Append(verification);
            note.Append("\nLog: ").Append(_currentLogPath);
            return note.ToString();
        }

        private void StartNewLog(string operation)
        {
            CloseLogWriter();
            string directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FileTransferGoblin",
                "Logs");
            Directory.CreateDirectory(directory);

            string fileName = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + operation.Replace(" ", "-") + ".log";
            _currentLogPath = Path.Combine(directory, fileName);
            _logWriter = new StreamWriter(new FileStream(_currentLogPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read), Encoding.UTF8);
            ActivityLogTextBox.Clear();
            AddLogLine("File Transfer Goblin — " + operation);
            AddLogLine("Started: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
            AddLogLine("Logs may contain confidential paths and filenames. Store and share them appropriately.");
        }

        private void AddLogLine(string message)
        {
            string formatted = DateTime.Now.ToString("HH:mm:ss") + " " + message;
            lock (_logLock)
            {
                if (_logWriter != null)
                {
                    try
                    {
                        _logWriter.WriteLine(formatted);
                        _logWriter.Flush();
                    }
                    catch (IOException ex)
                    {
                        CloseLogWriter();
                        formatted += " [Log write failed: " + ex.Message + "]";
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        CloseLogWriter();
                        formatted += " [Log write failed: " + ex.Message + "]";
                    }
                }
            }

            if (Dispatcher.CheckAccess())
            {
                AppendLogToUi(formatted);
            }
            else
            {
                Dispatcher.BeginInvoke(new Action(() => AppendLogToUi(formatted)));
            }
        }

        private void AppendLogToUi(string line)
        {
            ActivityLogTextBox.AppendText(line + Environment.NewLine);
            ActivityLogTextBox.ScrollToEnd();
        }

        private void CloseLogWriter()
        {
            lock (_logLock)
            {
                if (_logWriter != null)
                {
                    _logWriter.Dispose();
                    _logWriter = null;
                }
            }
        }

        private void ShowOperationError(string heading, Exception exception)
        {
            string detail = heading + ": " + exception.Message;
            AddLogLine("ERROR: " + detail);
            SetStatus("Failed — review log");
            MessageBox.Show(this, detail, "Transfer error", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private void SetBusy(bool busy)
        {
            TicketTextBox.IsEnabled = !busy;
            ApprovalTextBox.IsEnabled = !busy;
            SourceTextBox.IsEnabled = !busy;
            DestinationTextBox.IsEnabled = !busy;
            BrowseSourceButton.IsEnabled = !busy;
            BrowseDestinationButton.IsEnabled = !busy;
            IncludeEmptyFoldersCheckBox.IsEnabled = !busy;
            PreserveTimestampsCheckBox.IsEnabled = !busy;
            VerifyCheckBox.IsEnabled = !busy;
            DryRunButton.IsEnabled = !busy;
            StartCopyButton.IsEnabled = !busy;
            CancelButton.IsEnabled = busy;
        }

        private void SetStatus(string status)
        {
            StatusTextBlock.Text = status;
        }

        private void BrowseSource_Click(object sender, RoutedEventArgs e)
        {
            BrowseForFolder(SourceTextBox, "Select the source folder");
        }

        private void BrowseDestination_Click(object sender, RoutedEventArgs e)
        {
            BrowseForFolder(DestinationTextBox, "Select the destination folder");
        }

        private static void BrowseForFolder(System.Windows.Controls.TextBox target, string description)
        {
            using (Forms.FolderBrowserDialog dialog = new Forms.FolderBrowserDialog())
            {
                dialog.Description = description;
                dialog.ShowNewFolderButton = false;
                if (!String.IsNullOrWhiteSpace(target.Text) && Directory.Exists(target.Text.Trim()))
                {
                    dialog.SelectedPath = target.Text.Trim();
                }

                if (dialog.ShowDialog() == Forms.DialogResult.OK)
                {
                    target.Text = dialog.SelectedPath;
                }
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            if (_cancellation != null && !_cancellation.IsCancellationRequested)
            {
                SetStatus("Cancellation requested...");
                _cancellation.Cancel();
            }
        }

        private void OpenLog_Click(object sender, RoutedEventArgs e)
        {
            if (String.IsNullOrEmpty(_currentLogPath) || !File.Exists(_currentLogPath))
            {
                MessageBox.Show(this, "No transfer log has been created yet.", "Open log", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _currentLogPath,
                    UseShellExecute = true
                });
            }
            catch (Win32Exception ex)
            {
                MessageBox.Show(this, "The log could not be opened: " + ex.Message, "Open log", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (FileNotFoundException ex)
            {
                MessageBox.Show(this, "The log could not be found: " + ex.Message, "Open log", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CopyWorkNotes_Click(object sender, RoutedEventArgs e)
        {
            if (String.IsNullOrEmpty(_lastWorkNote))
            {
                MessageBox.Show(this, "Run a dry run or transfer first to create accurate work notes.", "Copy work notes", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                Clipboard.SetText(_lastWorkNote);
                MessageBox.Show(this, "Work notes copied to the clipboard.", "Copy work notes", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (System.Runtime.InteropServices.ExternalException ex)
            {
                MessageBox.Show(this, "Work notes could not be copied: " + ex.Message, "Copy work notes", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed && !e.Handled)
            {
                DragMove();
            }
        }

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            MaximizeButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (_isBusy)
            {
                e.Cancel = true;
                MessageBox.Show(
                    this,
                    "An operation is still running. Wait for it to finish before closing. Use Cancel while Robocopy is copying.",
                    "Transfer in progress",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private sealed class ProcessResult
        {
            public ProcessResult(int exitCode, bool cancelled)
            {
                ExitCode = exitCode;
                Cancelled = cancelled;
            }

            public int ExitCode { get; private set; }
            public bool Cancelled { get; private set; }
        }

        private sealed class VerificationResult
        {
            public int CheckedFiles { get; set; }
            public int MissingFiles { get; set; }
            public int MetadataMismatches { get; set; }
            public int UnverifiedReparsePoints { get; set; }
            public bool HasIssues
            {
                get { return MissingFiles > 0 || MetadataMismatches > 0 || UnverifiedReparsePoints > 0; }
            }

            public string ToSummary()
            {
                if (!HasIssues)
                {
                    return "Metadata matched for " + CheckedFiles + " source file(s); content hashes were not checked.";
                }

                return "Metadata comparison reported " + MissingFiles + " missing file(s), " +
                       MetadataMismatches + " mismatch(es) across " + CheckedFiles +
                       " checked file(s), and " + UnverifiedReparsePoints +
                       " reparse-point item(s) not followed or verified; content hashes were not checked.";
            }
        }
    }
}

// One-click setup for Mouse Without Borders Tweaks on another PC. Everything it installs (the repo files, the prebuilt
// tools and the Stream Deck plugin) is embedded as payload.zip by setup\build.ps1. It:
//   - checks PowerToys (per-user install) and Git (offers to install Git with winget),
//   - copies the files to %LOCALAPPDATA%\Programs\mwb8k, keeping an existing settings.ini,
//   - runs apply.ps1 to build and install the patched Mouse Without Borders (restarts PowerToys),
//   - removes MwbAutoPatch (auto re-patch at sign-in) if an older version installed it,
//   - optionally adds a Start Menu shortcut and the Stream Deck plugin.
// PowerToys updates replace the patched DLL: run apply.ps1 again afterwards.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        try
        {
            SetProcessDpiAwarenessContext(new IntPtr(-4)); // per-monitor v2
        }
        catch (EntryPointNotFoundException)
        {
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new SetupForm());
    }

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
}

internal sealed class SetupForm : Form
{
    private const int ContentWidth = 560;

    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string Target = Path.Combine(LocalAppData, "Programs", "mwb8k");
    private static readonly string[] Required = { "apply.ps1", "mwb.patch", "MouseWithoutBorders.csproj", "MwbSettings.exe" };
    private static readonly string PowerToysDir = Path.Combine(LocalAppData, "PowerToys");
    private static readonly string StreamDeckPlugins = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Elgato", "StreamDeck", "Plugins");

    private static readonly Color BackColorDark = Color.FromArgb(32, 32, 32);
    private static readonly Color FieldColor = Color.FromArgb(45, 45, 45);
    private static readonly Color TextColor = Color.FromArgb(240, 240, 240);
    private static readonly Color DimColor = Color.FromArgb(165, 165, 165);
    private static readonly Color AccentColor = Color.FromArgb(76, 194, 255);

    private readonly CheckBox shortcut;
    private readonly CheckBox streamDeck;
    private readonly TextBox log;
    private readonly Button install;
    private readonly Button close;
    private readonly Label status;
    private bool running;
    private string source;

    internal SetupForm()
    {
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Mouse Without Borders Tweaks setup";
        Font = new Font("Segoe UI", 9.75F);
        BackColor = BackColorDark;
        ForeColor = TextColor;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(20, 16, 20, 16);

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty, Location = new Point(Padding.Left, Padding.Top) };
        Controls.Add(layout);

        layout.Controls.Add(new Label { Text = "Set up Mouse Without Borders Tweaks on this PC", AutoSize = true, Font = new Font(Font.FontFamily, 12F, FontStyle.Bold), Margin = new Padding(0, 0, 0, 4) });
        layout.Controls.Add(Note("Builds the patched Mouse Without Borders for the PowerToys version installed here and restarts PowerToys. The first run downloads the .NET SDK and part of the PowerToys source, so it takes a few minutes.", 10));

        layout.Controls.Add(Option("Install the patched Mouse Without Borders", true, false));
        shortcut = Option("Add \"MWB Tweaks\" to the Start Menu (the settings window)", true, true);
        bool hasStreamDeck = Directory.Exists(StreamDeckPlugins);
        streamDeck = Option(hasStreamDeck ? "Install the Stream Deck plugin (Game Lock and PC Switch keys)" : "Install the Stream Deck plugin (Stream Deck isn't installed here)", hasStreamDeck, hasStreamDeck);
        layout.Controls.AddRange(new Control[] { shortcut, streamDeck });

        log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, Width = ContentWidth, Height = 240, BackColor = FieldColor, ForeColor = DimColor, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Consolas", 9F), Margin = new Padding(0, 12, 0, 10) };
        layout.Controls.Add(log);

        var buttons = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, MinimumSize = new Size(ContentWidth, 0), Margin = Padding.Empty };
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        status = new Label { AutoSize = true, ForeColor = DimColor, Anchor = AnchorStyles.Left, MaximumSize = new Size(ContentWidth - 200, 0) };
        install = MakeButton("Install");
        install.BackColor = AccentColor;
        install.ForeColor = Color.Black;
        install.Click += (s, e) => Start();
        close = MakeButton("Close");
        close.Click += (s, e) => Close();
        buttons.Controls.Add(status, 0, 0);
        buttons.Controls.Add(install, 1, 0);
        buttons.Controls.Add(close, 2, 0);
        layout.Controls.Add(buttons);
        AcceptButton = install;

        if (typeof(SetupForm).Assembly.GetManifestResourceInfo("payload.zip") == null)
        {
            install.Enabled = false;
            status.Text = "This setup was built without its files.";
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        _ = DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); // dark title bar
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (running && MessageBox.Show(this, "Setup is still running. Close anyway?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            e.Cancel = true;
        }

        base.OnFormClosing(e);
    }

    private void Start()
    {
        running = true;
        install.Enabled = shortcut.Enabled = streamDeck.Enabled = false;
        status.Text = "Setting up…";
        bool wantShortcut = shortcut.Checked, wantStreamDeck = streamDeck.Checked;

        new Thread(() =>
        {
            string result;
            try
            {
                result = Run(wantShortcut, wantStreamDeck);
            }
            catch (Exception ex)
            {
                Log("Error: " + ex.Message);
                result = "Setup failed: " + ex.Message;
            }
            finally
            {
                DeleteSource();
            }

            BeginInvoke((Action)(() =>
            {
                running = false;
                status.Text = result;
                install.Text = "Run again";
                install.Enabled = true;
            }));
        }) { IsBackground = true }.Start();
    }

    // Returns the line shown next to the buttons when it's done.
    private string Run(bool wantShortcut, bool wantStreamDeck)
    {
        string dll = Path.Combine(PowerToysDir, "PowerToys.MouseWithoutBorders.dll");
        if (!File.Exists(dll))
        {
            bool machineWide = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerToys", "PowerToys.MouseWithoutBorders.dll"));
            Log(machineWide
                ? "PowerToys is installed for all users (in Program Files). This needs the per-user install: uninstall it, then install PowerToys for your user (the \"per user\" installer on GitHub, or winget install Microsoft.PowerToys)."
                : "PowerToys isn't installed. Install it (winget install Microsoft.PowerToys, or from github.com/microsoft/PowerToys), turn on Mouse Without Borders, connect it to your other PC, then run this again.");
            return "PowerToys (per-user install) is needed first.";
        }

        Log($"PowerToys {FileVersionInfo.GetVersionInfo(dll).FileVersion} found.");

        string git = FindGit();
        if (git == null)
        {
            if (!Ask("Git is needed to download the PowerToys source. Install Git now with winget?\n\nThis accepts the winget source and Git license terms. Windows may ask for permission."))
            {
                return "Git is needed. Install it from git-scm.com and run this again.";
            }

            Log("Installing Git with winget…");
            RunProcess("winget", "install --id Git.Git -e --source winget --silent --accept-source-agreements --accept-package-agreements", null);
            git = FindGit();
            if (git == null)
            {
                return "Git didn't install. Install it from git-scm.com and run this again.";
            }
        }

        Log("Git found: " + git);

        // Stop the tools if an older copy is running, so their files can be replaced.
        foreach (string name in new[] { "MwbAutoPatch", "MwbSettings" })
        {
            foreach (Process p in Process.GetProcessesByName(name))
            {
                try
                {
                    p.Kill();
                    p.WaitForExit(3000);
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
                {
                }
            }
        }

        // Older versions set up MwbAutoPatch to re-patch at sign-in; that feature is gone, so remove it.
        using (RegistryKey run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
        {
            if (run?.GetValue("MwbAutoPatch") != null)
            {
                run.DeleteValue("MwbAutoPatch", false);
                Log("Removed the old MwbAutoPatch sign-in entry.");
            }
        }
        foreach (string old in new[] { "MwbAutoPatch.exe", "autopatch.log", "disabled" })
        {
            try
            {
                File.Delete(Path.Combine(Target, old));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
        }

        Log("Unpacking…");
        source = Path.Combine(Path.GetTempPath(), "MwbSetup-" + Guid.NewGuid().ToString("N"));
        using (Stream zip = typeof(SetupForm).Assembly.GetManifestResourceStream("payload.zip"))
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Read))
        {
            archive.ExtractToDirectory(source);
        }

        Log("Copying files to " + Target);
        CopyTree(source, Target, skip: "streamdeck-plugin");

        string missing = Required.FirstOrDefault(f => !File.Exists(Path.Combine(Target, f)));
        if (missing != null)
        {
            Log("Missing after copying: " + missing);
            return "Setup is missing " + missing + "; nothing was installed.";
        }

        Log("Building and installing the patched Mouse Without Borders (this restarts PowerToys)…");
        string path = Path.GetDirectoryName(git) + ";" + Environment.GetEnvironmentVariable("PATH");
        int exit = RunProcess(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"), $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{Path.Combine(Target, "apply.ps1")}\"", path);
        if (exit != 0)
        {
            return "Patching failed; see the log above.";
        }

        if (wantShortcut)
        {
            string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "MWB Tweaks.lnk");
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic link = shell.CreateShortcut(lnk);
            link.TargetPath = Path.Combine(Target, "MwbSettings.exe");
            link.WorkingDirectory = Target;
            link.Description = "Mouse Without Borders tweaks";
            link.Save();
            Log("Start Menu shortcut added: MWB Tweaks");
        }

        if (wantStreamDeck)
        {
            InstallStreamDeckPlugin();
        }

        Log("Done.");
        return wantStreamDeck ? "All set. Restart Stream Deck to load the plugin." : "All set. Open MWB Tweaks from the Start Menu to tune it.";
    }

    private void InstallStreamDeckPlugin()
    {
        string from = Path.Combine(source, "streamdeck-plugin", "com.colin.mwbtoggle.sdPlugin");
        string to = Path.Combine(StreamDeckPlugins, "com.colin.mwbtoggle.sdPlugin");
        if (!Directory.Exists(from))
        {
            Log("The Stream Deck plugin isn't in the files folder; skipped.");
            return;
        }

        // A running plugin locks its exe; move it aside, Stream Deck starts the new one next time.
        string exe = Path.Combine(to, "MwbToggle.exe");
        if (File.Exists(exe))
        {
            string old = exe + ".old";
            try
            {
                File.Delete(old);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            try
            {
                File.Move(exe, old);
            }
            catch (IOException)
            {
            }
        }

        CopyTree(from, to, null);
        Log("Stream Deck plugin installed. Quit and reopen Stream Deck, then drag Game Lock and PC Switch onto keys (category: Mouse Without Borders).");
    }

    private void DeleteSource()
    {
        try
        {
            if (source != null && Directory.Exists(source))
            {
                Directory.Delete(source, true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void CopyTree(string from, string to, string skip)
    {
        foreach (string dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
        {
            string rel = dir.Substring(from.Length).TrimStart('\\');
            if (skip == null || !rel.StartsWith(skip, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(Path.Combine(to, rel));
            }
        }

        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string rel = file.Substring(from.Length).TrimStart('\\');
            if (skip != null && rel.StartsWith(skip, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Keep the settings someone has already tuned.
            string dest = Path.Combine(to, rel);
            if (rel.Equals("settings.ini", StringComparison.OrdinalIgnoreCase) && File.Exists(dest))
            {
                continue;
            }

            File.Copy(file, dest, true);
        }
    }

    private static string FindGit()
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var candidates = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(';')
            .Where(d => d.Length > 0)
            .Select(d => Path.Combine(d.Trim('"'), "git.exe"))
            .Concat(new[] { Path.Combine(pf, @"Git\cmd\git.exe"), Path.Combine(LocalAppData, @"Programs\Git\cmd\git.exe") });

        foreach (string c in candidates)
        {
            try
            {
                if (File.Exists(c))
                {
                    return c;
                }
            }
            catch (ArgumentException)
            {
            }
        }

        return null;
    }

    // Runs a program, showing its output in the log. Returns its exit code (-1 if it couldn't start).
    private int RunProcess(string file, string args, string path)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        if (path != null)
        {
            psi.EnvironmentVariables["PATH"] = path;
        }

        try
        {
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, e) => Log(e.Data);
                p.ErrorDataReceived += (s, e) => Log(e.Data);
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                return p.ExitCode;
            }
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Log($"Couldn't run {Path.GetFileName(file)}: {ex.Message}");
            return -1;
        }
    }

    private bool Ask(string question) =>
        (bool)Invoke((Func<bool>)(() => MessageBox.Show(this, question, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes));

    private void Log(string line)
    {
        if (line == null)
        {
            return;
        }

        BeginInvoke((Action)(() =>
        {
            log.AppendText(line + Environment.NewLine);
        }));
    }

    private CheckBox Option(string text, bool isChecked, bool enabled) =>
        new CheckBox { Text = text, AutoSize = true, Checked = isChecked, Enabled = enabled, Margin = new Padding(0, 2, 0, 2) };

    private static Label Note(string text, int bottom) => new Label { Text = text, AutoSize = true, ForeColor = DimColor, MaximumSize = new Size(ContentWidth, 0), Margin = new Padding(0, 2, 0, bottom) };

    private static Button MakeButton(string text)
    {
        var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(96, 32), FlatStyle = FlatStyle.Flat, BackColor = FieldColor, ForeColor = TextColor, Margin = new Padding(8, 0, 0, 0), UseVisualStyleBackColor = false };
        b.FlatAppearance.BorderColor = Color.FromArgb(70, 70, 70);
        return b;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

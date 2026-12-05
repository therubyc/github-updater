using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool firstInstance;
        using (var instance = new Mutex(true, @"Local\GitHubVST3Installer", out firstInstance))
        {
            if (!firstInstance)
            {
                MessageBox.Show("Der VST3-Installer ist bereits geöffnet.", "VST3 Installer");
                return;
            }
            Application.Run(new InstallerWindow());
        }
    }
}

internal sealed class InstallerWindow : Form
{
    private const int MaxRecent = 5;
    private const string Outdated = "Update verfügbar";
    private const string UpToDate = "Aktuell";

    private static readonly Color Canvas = Color.FromArgb(245, 246, 242);
    private static readonly Color Surface = Color.White;
    private static readonly Color Ink = Color.FromArgb(22, 32, 29);
    private static readonly Color Muted = Color.FromArgb(83, 99, 92);
    private static readonly Color Accent = Color.FromArgb(20, 90, 68);
    private static readonly Color AccentSoft = Color.FromArgb(226, 238, 232);
    private static readonly Color Border = Color.FromArgb(214, 221, 216);
    private static readonly Color Warn = Color.FromArgb(166, 99, 16);
    private static readonly Color Danger = Color.FromArgb(151, 51, 36);

    private readonly TabControl tabs = new TabControl();
    private readonly TabPage installTab = new TabPage("Installieren");
    private readonly TabPage updateTab = new TabPage("Updates");
    private readonly TextBox repo = new TextBox();
    private readonly Button install = new Button();
    private readonly LinkLabel login = new LinkLabel();
    private readonly LinkLabel allRepos = new LinkLabel();
    private readonly Label historyLabel = new Label();
    private readonly LinkLabel[] historyLinks = new LinkLabel[MaxRecent];
    private readonly TextBox prefixBox = new TextBox();
    private readonly Button check = new Button();
    private readonly Button selectOutdated = new Button();
    private readonly Button update = new Button();
    private readonly ListView builds = new ListView();
    private readonly Panel statusCard = new Panel();
    private readonly Label status = new Label();
    private readonly TextBox detail = new TextBox();
    private readonly List<string> history = new List<string>();
    private readonly Dictionary<string, Dictionary<string, string>> installedBuilds =
        new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
    private readonly string historyPath;
    private readonly string buildsPath;
    private readonly ToolTip linkHints = new ToolTip();
    private bool busy;

    public InstallerWindow(string historyFile = null)
    {
        string dataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitHubVST3Installer");
        historyPath = historyFile ?? Path.Combine(dataFolder, "recent-repos.txt");
        buildsPath = Path.Combine(dataFolder, "installed-builds.json");

        Text = "VST3 Installer";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(580, 646);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Font = new Font("Segoe UI", 10f);
        BackColor = Canvas;
        ForeColor = Ink;

        var title = new Label {
            Text = "VST3 Installer", Font = new Font("Segoe UI Semibold", 22f),
            AutoSize = true, Location = new Point(26, 18), ForeColor = Ink
        };
        var subtitle = new Label {
            Text = "Windows-Builds aus GitHub Actions", ForeColor = Muted,
            AutoSize = true, Location = new Point(29, 62)
        };

        tabs.Bounds = new Rectangle(24, 100, 532, 380);
        tabs.Font = new Font("Segoe UI Semibold", 10f);
        tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
        tabs.SizeMode = TabSizeMode.Fixed;
        tabs.ItemSize = new Size(150, 36);
        tabs.DrawItem += DrawTab;
        installTab.BackColor = Surface;
        updateTab.BackColor = Surface;
        tabs.TabPages.Add(installTab);
        tabs.TabPages.Add(updateTab);

        BuildInstallTab();
        BuildUpdateTab();

        statusCard.Bounds = new Rectangle(24, 496, 532, 130);
        statusCard.BackColor = Border;
        var statusSurface = new Panel { BackColor = Surface, Bounds = new Rectangle(1, 1, 530, 128) };
        status.Bounds = new Rectangle(18, 14, 494, 24);
        status.Font = new Font("Segoe UI Semibold", 11f);
        status.ForeColor = Accent;
        status.AutoEllipsis = true;
        status.Text = "Bereit";
        detail.Bounds = new Rectangle(18, 44, 494, 74);
        detail.Multiline = true;
        detail.ScrollBars = ScrollBars.Vertical;
        detail.ReadOnly = true;
        detail.BorderStyle = BorderStyle.None;
        detail.BackColor = Surface;
        detail.ForeColor = Muted;
        detail.Text = "Ableton Live vor der Installation schließen.";
        detail.AccessibleName = "Statusdetails";
        statusSurface.Controls.Add(status);
        statusSurface.Controls.Add(detail);
        statusCard.Controls.Add(statusSurface);

        Controls.AddRange(new Control[] { title, subtitle, tabs, statusCard });
        ScaleToDpi(this);
        tabs.ItemSize = new Size(Zoom(150), Zoom(36));
        ScaleColumns(builds);
        Shown += delegate { repo.Focus(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e) {
            if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        };

        LoadHistory();
        LoadBuilds();
        ShowHistory();
    }

    // Das Layout ist für 96 DPI ausgelegt und wird hier auf die Windows-Skalierung vergrößert.
    private static float DpiFactor()
    {
        using (var graphics = Graphics.FromHwnd(IntPtr.Zero)) return graphics.DpiX / 96f;
    }

    private static int Zoom(int value)
    {
        return (int)Math.Round(value * DpiFactor());
    }

    private static void ScaleToDpi(Form form)
    {
        float factor = DpiFactor();
        form.Scale(new SizeF(factor, factor));
    }

    private static void ScaleColumns(ListView list)
    {
        foreach (ColumnHeader column in list.Columns) column.Width = Zoom(column.Width);
    }

    private void BuildInstallTab()
    {
        var label = new Label {
            Text = "GitHub-Repo-Links · ein Link pro Zeile", ForeColor = Muted,
            AutoSize = true, Location = new Point(20, 16)
        };
        var inputBorder = new Panel { BackColor = Border, Bounds = new Rectangle(20, 40, 488, 96) };
        var inputSurface = new Panel { BackColor = Surface, Bounds = new Rectangle(1, 1, 486, 94) };
        repo.AccessibleName = label.Text;
        repo.Multiline = true;
        repo.ScrollBars = ScrollBars.Vertical;
        repo.AcceptsReturn = true;
        repo.Font = new Font("Segoe UI", 11f);
        repo.BorderStyle = BorderStyle.None;
        repo.Bounds = new Rectangle(12, 10, 462, 74);
        repo.KeyDown += delegate(object control, KeyEventArgs key) {
            if (!key.Control || key.KeyCode != Keys.Enter) return;
            key.SuppressKeyPress = true;
            install.PerformClick();
        };
        inputSurface.Controls.Add(repo);
        inputBorder.Controls.Add(inputSurface);

        install.Text = "Installieren";
        install.Bounds = new Rectangle(20, 150, 150, 38);
        StylePrimary(install);
        install.Click += InstallClicked;

        login.Text = "Bei GitHub anmelden";
        login.AutoSize = true;
        login.LinkColor = Accent;
        login.ActiveLinkColor = Ink;
        login.Location = new Point(188, 161);
        login.LinkClicked += LoginClicked;

        allRepos.Text = "Repo-Übersicht";
        allRepos.AutoSize = true;
        allRepos.LinkColor = Accent;
        allRepos.ActiveLinkColor = Ink;
        allRepos.Location = new Point(394, 161);
        allRepos.LinkClicked += OpenRepoOverview;

        historyLabel.Text = "Letzte Repos";
        historyLabel.Font = new Font("Segoe UI Semibold", 10f);
        historyLabel.ForeColor = Ink;
        historyLabel.AutoSize = true;
        historyLabel.Location = new Point(20, 204);

        for (int i = 0; i < MaxRecent; i++)
        {
            var link = new LinkLabel {
                AutoEllipsis = true, LinkColor = Accent, ActiveLinkColor = Ink,
                Location = new Point(20, 228 + 22 * i), Size = new Size(488, 20), Visible = false
            };
            link.LinkClicked += delegate { if (link.Tag != null) SelectRepo((string)link.Tag); };
            historyLinks[i] = link;
            installTab.Controls.Add(link);
        }

        installTab.Controls.Add(label);
        installTab.Controls.Add(inputBorder);
        installTab.Controls.Add(install);
        installTab.Controls.Add(login);
        installTab.Controls.Add(allRepos);
        installTab.Controls.Add(historyLabel);
    }

    private void BuildUpdateTab()
    {
        var label = new Label {
            Text = "Repos, deren Name diesen Text enthält (z. B. dvd)", ForeColor = Muted,
            AutoSize = true, Location = new Point(20, 16)
        };
        prefixBox.Font = new Font("Segoe UI", 11f);
        prefixBox.Bounds = new Rectangle(20, 40, 330, 30);
        prefixBox.AccessibleName = label.Text;
        prefixBox.KeyDown += delegate(object control, KeyEventArgs key) {
            if (key.KeyCode != Keys.Enter) return;
            key.SuppressKeyPress = true;
            check.PerformClick();
        };

        check.Text = "Repos prüfen";
        check.Bounds = new Rectangle(364, 39, 144, 32);
        StylePrimary(check);
        check.Click += CheckClicked;

        builds.View = View.Details;
        builds.FullRowSelect = true;
        builds.CheckBoxes = true;
        builds.HideSelection = false;
        builds.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        builds.BorderStyle = BorderStyle.FixedSingle;
        builds.BackColor = Surface;
        builds.Bounds = new Rectangle(20, 84, 488, 200);
        builds.AccessibleName = "Gefundene Repos";
        builds.Columns.Add("Repo", 168);
        builds.Columns.Add("Status", 130);
        builds.Columns.Add("Installiert", 76);
        builds.Columns.Add("Neuester", 90);

        selectOutdated.Text = "Alle Updates wählen";
        selectOutdated.Bounds = new Rectangle(20, 296, 180, 34);
        StyleSecondary(selectOutdated);
        selectOutdated.Click += SelectOutdatedClicked;

        update.Text = "Ausgewählte aktualisieren";
        update.Bounds = new Rectangle(288, 296, 220, 34);
        StylePrimary(update);
        update.Click += UpdateClicked;

        updateTab.Controls.Add(label);
        updateTab.Controls.Add(prefixBox);
        updateTab.Controls.Add(check);
        updateTab.Controls.Add(builds);
        updateTab.Controls.Add(selectOutdated);
        updateTab.Controls.Add(update);
    }

    private void DrawTab(object sender, DrawItemEventArgs e)
    {
        bool selected = e.Index == tabs.SelectedIndex;
        using (var background = new SolidBrush(selected ? Surface : Canvas))
            e.Graphics.FillRectangle(background, e.Bounds);
        TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, tabs.Font, e.Bounds,
            selected ? Ink : Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (selected)
        {
            using (var accent = new SolidBrush(Accent))
                e.Graphics.FillRectangle(accent, new Rectangle(e.Bounds.X, e.Bounds.Bottom - 3, e.Bounds.Width, 3));
        }
    }

    private static void StylePrimary(Button button)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(14, 72, 54);
        button.BackColor = Accent;
        button.ForeColor = Color.White;
        button.Font = new Font("Segoe UI Semibold", 10f);
        button.Cursor = Cursors.Hand;
        button.UseVisualStyleBackColor = false;
    }

    private static void StyleSecondary(Button button)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = Border;
        button.FlatAppearance.MouseOverBackColor = AccentSoft;
        button.BackColor = Surface;
        button.ForeColor = Ink;
        button.Font = new Font("Segoe UI Semibold", 10f);
        button.Cursor = Cursors.Hand;
        button.UseVisualStyleBackColor = false;
    }

    private static string FindGitHubCli()
    {
        string[] directories = {
            Environment.GetEnvironmentVariable("ProgramW6432"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
        };
        foreach (string directory in directories)
        {
            if (String.IsNullOrEmpty(directory)) continue;
            string candidate = Path.Combine(directory, "GitHub CLI", "gh.exe");
            if (File.Exists(candidate)) return candidate;
        }
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            if (String.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory.Trim('"'))) continue;
            string candidate = Path.Combine(directory.Trim('"'), "gh.exe");
            if (File.Exists(candidate)) return candidate;
        }
        throw new InvalidOperationException("GitHub CLI fehlt. Installation: winget install --id GitHub.cli -e");
    }

    private static ProcessStartInfo PowerShell(string script, bool visible)
    {
        string command = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return new ProcessStartInfo {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            Arguments = "-NoLogo -NoProfile " + (visible ? "-NoExit " : "-NonInteractive ") + "-EncodedCommand " + command,
            UseShellExecute = false, CreateNoWindow = !visible,
            RedirectStandardOutput = !visible, RedirectStandardError = !visible, RedirectStandardInput = !visible,
            WorkingDirectory = Environment.SystemDirectory,
            StandardOutputEncoding = visible ? null : Encoding.UTF8,
            StandardErrorEncoding = visible ? null : Encoding.UTF8
        };
    }

    private static string ReadWorker()
    {
        using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("InstallerWorker.ps1")))
            return reader.ReadToEnd();
    }

    private void LoginClicked(object sender, LinkLabelLinkClickedEventArgs e)
    {
        try
        {
            var start = PowerShell(@"& $env:VST3_GH_EXE auth login --web --hostname github.com", true);
            start.EnvironmentVariables["VST3_GH_EXE"] = FindGitHubCli();
            using (Process.Start(start)) { }
        }
        catch (Exception error) { SetStatus("Anmeldung konnte nicht starten", error.Message, true); }
    }

    private async void InstallClicked(object sender, EventArgs e)
    {
        if (busy) return;

        var invalid = new List<string>();
        var urls = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string token in Regex.Split(repo.Text.Trim(), @"[\s,;]+"))
        {
            if (token.Length == 0) continue;
            string url = NormalizeRepo(token);
            if (url == null) invalid.Add(token);
            else if (seen.Add(url)) urls.Add(url);
        }

        if (urls.Count == 0)
        {
            SetStatus("Repo-Links prüfen", "Beispiel: https://github.com/therubyc/dvd-layer", true);
            repo.Focus();
            return;
        }

        await InstallRepos(urls, invalid);
    }

    // Arbeitet die Repos nacheinander ab und gibt die erfolgreich installierten URLs zurück.
    private async Task<HashSet<string>> InstallRepos(List<string> urls, List<string> invalid)
    {
        var succeeded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        SetBusy(true);
        var results = invalid.Select(value => "Ungültiger Link: " + value).ToList();
        string historyError = RememberRepos(urls);
        int completed = 0;
        int failed = invalid.Count;
        bool liveOpened = false;
        try
        {
            string cli = FindGitHubCli();
            for (int i = 0; i < urls.Count; i++)
            {
                string url = urls[i];
                string progress = String.Format("{0}/{1} · {2}", i + 1, urls.Count, RepoPath(url));
                SetStatus(progress, "Suche nach Windows-Builds …", false);
                try
                {
                    string installed = await Task.Run(() => RunInstaller(url, cli, progress, urls.Count > 1));
                    results.Add(RepoPath(url) + " · Installiert: " + installed);
                    succeeded.Add(url);
                    completed++;
                }
                catch (Exception error)
                {
                    results.Add(RepoPath(url) + " · " + error.Message);
                    failed++;
                    if (error is LiveOpenException)
                    {
                        liveOpened = true;
                        foreach (string pending in urls.Skip(i + 1))
                            results.Add(RepoPath(pending) + " · Ausstehend");
                        break;
                    }
                }
            }

            string heading = liveOpened ? "Ableton Live ist offen" :
                urls.Count == 1 && completed == 1 && failed == 0 ? "Installiert" :
                String.Format("{0} installiert · {1} mit Fehler", completed, failed);
            SetStatus(heading, String.Join(Environment.NewLine, results) + historyError, failed > 0);
        }
        catch (Exception error)
        {
            SetStatus("Installation gestoppt", error.Message + historyError, true);
        }
        finally
        {
            detail.SelectionStart = 0;
            detail.ScrollToCaret();
            SetBusy(false);
        }
        return succeeded;
    }

    private void CheckClicked(object sender, EventArgs e)
    {
        if (busy) return;
        string prefix = prefixBox.Text.Trim();
        if (prefix.Length == 0)
        {
            SetStatus("Name fehlt", "Gib einen Teil des Repo-Namens ein, z. B. dvd.", true);
            prefixBox.Focus();
            return;
        }
        CheckRepos(prefix);
    }

    private async void CheckRepos(string prefix)
    {
        SetBusy(true);
        builds.Items.Clear();
        var problems = new List<string>();
        try
        {
            string cli = FindGitHubCli();
            SetStatus("Suche Repos …", "Repos mit „" + prefix + "“ im Namen werden gesucht.", false);
            string listing = await Task.Run(() => QueryWorker("list", null, cli));
            var matches = listing.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(line => line.StartsWith("REPO|", StringComparison.Ordinal))
                .Select(line => line.Substring(5))
                .Where(item => item.Substring(item.IndexOf('/') + 1).IndexOf(prefix, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (matches.Count == 0)
            {
                SetStatus("Keine Treffer", "Kein Repo enthält „" + prefix + "“ im Namen.", false);
                return;
            }

            for (int i = 0; i < matches.Count; i++)
            {
                string path = matches[i];
                string url = "https://github.com/" + path;
                ListViewItem row = AddBuildRow(path, url);
                SetStatus(String.Format("Prüfe {0}/{1} · {2}", i + 1, matches.Count, path), "", false);
                try
                {
                    string answer = await Task.Run(() => QueryWorker("check", url, cli));
                    string latest = answer.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .FirstOrDefault(line => line.StartsWith("LATEST|", StringComparison.Ordinal));
                    if (latest == null) throw new InvalidOperationException("Keine Antwort von GitHub.");

                    string[] parts = latest.Split('|');
                    if (parts.Length < 3)
                    {
                        SetRow(row, "Keine Builds", Danger, "—", "—");
                        row.Checked = false;
                        continue;
                    }

                    string runId = parts[1];
                    string latestSha = ShortSha(parts[2]);
                    Dictionary<string, string> installed = InstalledFor(path);
                    if (installed == null)
                    {
                        SetRow(row, "Nicht installiert", Muted, "—", latestSha);
                    }
                    else if (String.Equals(installed["run"], runId, StringComparison.Ordinal))
                    {
                        SetRow(row, UpToDate, Accent, ShortSha(installed["sha"]), latestSha);
                    }
                    else
                    {
                        SetRow(row, Outdated, Warn, ShortSha(installed["sha"]), latestSha);
                    }
                    row.Checked = row.SubItems[1].Text == Outdated;
                }
                catch (Exception error)
                {
                    SetRow(row, "Fehler", Danger, "—", "—");
                    row.Checked = false;
                    problems.Add(path + " · " + error.Message);
                }
            }

            int updates = builds.Items.Cast<ListViewItem>().Count(item => item.SubItems[1].Text == Outdated);
            int unknown = builds.Items.Cast<ListViewItem>().Count(item => item.SubItems[1].Text == "Nicht installiert");
            string heading = updates > 0 ? String.Format("{0} Update(s) verfügbar", updates)
                : problems.Count > 0 ? String.Format("{0} Repo(s) mit Fehler", problems.Count)
                : unknown > 0 ? String.Format("{0} Repo(s) nicht installiert", unknown)
                : "Prüfung abgeschlossen";
            string message = String.Format("{0} Repo(s) mit „{1}“ geprüft.", matches.Count, prefix);
            if (problems.Count > 0) message += Environment.NewLine + String.Join(Environment.NewLine, problems);
            SetStatus(heading, message, problems.Count > 0);
        }
        catch (Exception error)
        {
            SetStatus("Prüfung gestoppt", error.Message, true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SelectOutdatedClicked(object sender, EventArgs e)
    {
        foreach (ListViewItem row in builds.Items)
            row.Checked = row.SubItems[1].Text == Outdated;
    }

    private async void UpdateClicked(object sender, EventArgs e)
    {
        if (busy) return;
        var urls = new List<string>();
        foreach (ListViewItem row in builds.CheckedItems) urls.Add((string)row.Tag);
        if (urls.Count == 0)
        {
            SetStatus("Nichts ausgewählt", "Hake die Repos an, die aktualisiert werden sollen.", true);
            return;
        }

        HashSet<string> succeeded = await InstallRepos(urls, new List<string>());
        foreach (ListViewItem row in builds.Items)
        {
            if (!succeeded.Contains((string)row.Tag)) continue;
            string latest = row.SubItems[3].Text;
            SetRow(row, UpToDate, Accent, latest, latest);
            row.Checked = false;
        }
    }

    private ListViewItem AddBuildRow(string path, string url)
    {
        var row = new ListViewItem(path) { Tag = url, UseItemStyleForSubItems = false };
        row.SubItems.Add("Prüfe …");
        row.SubItems.Add("—");
        row.SubItems.Add("—");
        builds.Items.Add(row);
        return row;
    }

    private static void SetRow(ListViewItem row, string state, Color color, string installed, string latest)
    {
        row.SubItems[1].Text = state;
        row.SubItems[1].ForeColor = color;
        row.SubItems[2].Text = installed;
        row.SubItems[3].Text = latest;
    }

    private static string ShortSha(string sha)
    {
        if (String.IsNullOrEmpty(sha)) return "—";
        return sha.Length > 7 ? sha.Substring(0, 7) : sha;
    }

    private Dictionary<string, string> InstalledFor(string repoPath)
    {
        lock (installedBuilds)
        {
            Dictionary<string, string> record;
            return installedBuilds.TryGetValue(repoPath, out record) ? record : null;
        }
    }

    // Fragt GitHub über das Worker-Skript ab, ohne etwas herunterzuladen.
    private static string QueryWorker(string mode, string url, string cli)
    {
        var start = PowerShell(ReadWorker(), false);
        start.EnvironmentVariables["VST3_MODE"] = mode;
        start.EnvironmentVariables["VST3_REPO_URL"] = url ?? "";
        start.EnvironmentVariables["VST3_GH_EXE"] = cli;
        using (var process = Process.Start(start))
        {
            Task<string> errorText = process.StandardError.ReadToEndAsync();
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            string errors = errorText.Result;
            if (process.ExitCode == 0) return output;
            throw new InvalidOperationException(WorkerError(errors));
        }
    }

    private static string WorkerError(string stderr)
    {
        var lines = stderr.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        string main = lines.FirstOrDefault(line => line.StartsWith("ERROR|", StringComparison.Ordinal));
        string message = main != null ? main.Substring(6) : "Die GitHub-Abfrage ist fehlgeschlagen.";
        var extra = lines.Where(line => !line.StartsWith("ERROR|", StringComparison.Ordinal)).Take(3).ToList();
        if (extra.Count > 0) message += " " + String.Join(" ", extra);
        return message;
    }

    private sealed class LiveOpenException : Exception
    {
        public LiveOpenException(string message) : base(message) { }
    }

    private string RunInstaller(string url, string cli, string progress, bool batch)
    {
        var start = PowerShell(ReadWorker(), false);
        start.EnvironmentVariables["VST3_MODE"] = "install";
        start.EnvironmentVariables["VST3_REPO_URL"] = url;
        start.EnvironmentVariables["VST3_GH_EXE"] = cli;
        start.EnvironmentVariables["VST3_BATCH"] = batch ? "1" : "0";
        var installed = new List<string>();
        var errors = new List<string>();
        var diagnostics = new List<string>();
        string runId = null;
        string sha = null;
        using (var process = new Process { StartInfo = start })
        {
            process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs line) {
                if (String.IsNullOrWhiteSpace(line.Data)) return;
                if (line.Data.StartsWith("CHOICE|", StringComparison.Ordinal))
                {
                    var items = new JavaScriptSerializer().Deserialize<string[]>(line.Data.Substring(7));
                    int choice = (int)Invoke(new Func<int>(() => ChoosePlugin(items)));
                    process.StandardInput.WriteLine(choice);
                }
                else if (line.Data.StartsWith("RUN|", StringComparison.Ordinal))
                {
                    string[] parts = line.Data.Split('|');
                    if (parts.Length >= 3)
                    {
                        runId = parts[1];
                        sha = parts[2];
                    }
                }
                else if (line.Data.StartsWith("INSTALLED|", StringComparison.Ordinal))
                    installed.Add(Path.GetFileName(line.Data.Substring(10)));
                else
                    BeginInvoke(new Action(() => SetStatus(progress, line.Data, false)));
            };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs line) {
                if (String.IsNullOrWhiteSpace(line.Data)) return;
                if (line.Data.StartsWith("ERROR|", StringComparison.Ordinal)) errors.Add(line.Data.Substring(6));
                else diagnostics.Add(line.Data);
            };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();

            if (process.ExitCode == 0 && installed.Count > 0)
            {
                if (runId != null) SaveBuild(RepoPath(url), runId, sha);
                return String.Join(", ", installed);
            }

            string error = errors.Count == 0 ? "Die Installation konnte nicht abgeschlossen werden." : errors[errors.Count - 1];
            if (error.StartsWith("GitHub CLI", StringComparison.Ordinal) && diagnostics.Count > 0)
                error += " " + String.Join(" ", diagnostics.Take(3));
            if (error.StartsWith("ABLETON|", StringComparison.Ordinal))
                throw new LiveOpenException(error.Substring(8));
            if (installed.Count > 0) error += " Bereits installiert: " + String.Join(", ", installed);
            throw new InvalidOperationException(error);
        }
    }

    // Merkt sich, welcher Build eines Repos zuletzt installiert wurde.
    private void SaveBuild(string repoPath, string runId, string sha)
    {
        lock (installedBuilds)
        {
            installedBuilds[repoPath] = new Dictionary<string, string> { { "run", runId }, { "sha", sha ?? "" } };
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(buildsPath));
                File.WriteAllText(buildsPath, new JavaScriptSerializer().Serialize(installedBuilds), new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void LoadBuilds()
    {
        try
        {
            if (!File.Exists(buildsPath)) return;
            var saved = new JavaScriptSerializer()
                .Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(buildsPath));
            if (saved == null) return;
            foreach (var pair in saved)
            {
                if (pair.Value != null && pair.Value.ContainsKey("run")) installedBuilds[pair.Key] = pair.Value;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (Exception) { }
    }

    private int ChoosePlugin(string[] items)
    {
        using (var dialog = new Form {
            Text = "VST3 auswählen", StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
            ClientSize = new Size(500, 242), Font = Font, BackColor = Canvas
        })
        {
            var list = new ListBox {
                Bounds = new Rectangle(15, 15, 470, 171), HorizontalScrollbar = true
            };
            list.Items.AddRange(items);
            list.SelectedIndex = 0;
            var confirm = new Button {
                Text = "Installieren", DialogResult = DialogResult.OK,
                Bounds = new Rectangle(266, 195, 106, 33)
            };
            var cancel = new Button {
                Text = "Abbrechen", DialogResult = DialogResult.Cancel,
                Bounds = new Rectangle(379, 195, 106, 33)
            };
            StylePrimary(confirm);
            StyleSecondary(cancel);
            dialog.Controls.AddRange(new Control[] { list, confirm, cancel });
            ScaleToDpi(dialog);
            dialog.AcceptButton = confirm;
            dialog.CancelButton = cancel;
            list.DoubleClick += delegate { if (list.SelectedIndex >= 0) dialog.DialogResult = DialogResult.OK; };
            return dialog.ShowDialog(this) == DialogResult.OK ? list.SelectedIndex + 1 : 0;
        }
    }

    private void OpenRepoOverview(object sender, LinkLabelLinkClickedEventArgs e)
    {
        using (var dialog = new Form {
            Text = "Repo-Übersicht", StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
            AutoScaleMode = AutoScaleMode.None,
            ClientSize = new Size(540, 412), Font = Font, BackColor = Canvas, ForeColor = Ink
        })
        {
            var searchLabel = new Label {
                Text = "Repos suchen", AutoSize = true, Location = new Point(20, 16)
            };
            var search = new TextBox {
                AccessibleName = searchLabel.Text, Location = new Point(20, 40), Width = 500
            };
            var repos = new ListView {
                View = View.Details, HeaderStyle = ColumnHeaderStyle.Nonclickable,
                FullRowSelect = true, MultiSelect = true, HideSelection = false,
                Bounds = new Rectangle(20, 77, 500, 247), AccessibleName = "Gespeicherte Repos"
            };
            repos.Columns.Add("Repo", 285);
            repos.Columns.Add("GitHub-Konto", 186);

            var result = new Label {
                ForeColor = Muted, AutoSize = true, Location = new Point(20, 333)
            };
            var select = new Button {
                Text = "Links übernehmen", Bounds = new Rectangle(229, 365, 160, 32),
                DialogResult = DialogResult.OK
            };
            var close = new Button {
                Text = "Schließen", Bounds = new Rectangle(399, 365, 121, 32),
                DialogResult = DialogResult.Cancel
            };
            StylePrimary(select);
            StyleSecondary(close);

            Action refresh = delegate {
                string query = search.Text.Trim();
                repos.BeginUpdate();
                repos.Items.Clear();
                foreach (string url in history.OrderBy(RepoName, StringComparer.CurrentCultureIgnoreCase)
                                              .ThenBy(value => value, StringComparer.OrdinalIgnoreCase))
                {
                    string path = url.Substring("https://github.com/".Length);
                    if (path.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var row = new ListViewItem(RepoName(url)) { Tag = url };
                    row.SubItems.Add(path.Substring(0, path.IndexOf('/')));
                    repos.Items.Add(row);
                }
                if (repos.Items.Count > 0) repos.Items[0].Selected = true;
                repos.EndUpdate();
                select.Enabled = repos.SelectedItems.Count > 0;
                result.Text = history.Count == 0 ? "Noch keine Repos gespeichert." :
                    repos.Items.Count == 0 ? "Keine passenden Repos." : "Strg+Klick wählt mehrere Repos aus.";
            };

            search.TextChanged += delegate { refresh(); };
            search.KeyDown += delegate(object control, KeyEventArgs key) {
                if (key.KeyCode != Keys.Down || repos.Items.Count == 0) return;
                repos.Focus();
                if (repos.SelectedItems.Count == 0) repos.Items[0].Selected = true;
                repos.SelectedItems[0].Focused = true;
                key.SuppressKeyPress = true;
            };
            repos.SelectedIndexChanged += delegate { select.Enabled = repos.SelectedItems.Count > 0; };
            repos.ItemActivate += delegate {
                if (select.Enabled) dialog.DialogResult = DialogResult.OK;
            };

            dialog.Controls.AddRange(new Control[] {searchLabel, search, repos, result, select, close});
            ScaleToDpi(dialog);
            ScaleColumns(repos);
            dialog.AcceptButton = select;
            dialog.CancelButton = close;
            dialog.Shown += delegate { refresh(); search.Focus(); };
            if (dialog.ShowDialog(this) == DialogResult.OK && repos.SelectedItems.Count > 0)
                SelectRepos(repos.SelectedItems.Cast<ListViewItem>().Select(row => (string)row.Tag).ToList());
        }
    }

    private static string RepoPath(string url)
    {
        return url.Substring("https://github.com/".Length);
    }

    private static string RepoName(string url)
    {
        return url.Substring(url.LastIndexOf('/') + 1);
    }

    private void SelectRepo(string url) { SelectRepos(new[] { url }); }

    private void SelectRepos(IList<string> urls)
    {
        tabs.SelectedTab = installTab;
        repo.Text = String.Join(Environment.NewLine, urls);
        repo.Focus();
        repo.SelectionStart = repo.TextLength;
        string error = RememberRepos(urls);
        SetStatus("Bereit", "Klicke auf Installieren, um die Warteschlange zu starten." + error, false);
    }

    private static string NormalizeRepo(string text)
    {
        var match = Regex.Match(text.Trim(), @"^https://github\.com/([a-z0-9-]+)/([a-z0-9_.-]+)/?$", RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        string name = Regex.Replace(match.Groups[2].Value, @"\.git$", "", RegexOptions.IgnoreCase);
        if (name == "" || name == "." || name == "..") return null;
        return "https://github.com/" + match.Groups[1].Value + "/" + name;
    }

    private void LoadHistory()
    {
        try
        {
            if (!File.Exists(historyPath)) return;
            foreach (string line in File.ReadLines(historyPath))
            {
                string url = NormalizeRepo(line);
                if (url == null || history.Exists(item => String.Equals(item, url, StringComparison.OrdinalIgnoreCase))) continue;
                history.Add(url);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string RememberRepos(IList<string> urls)
    {
        for (int i = urls.Count - 1; i >= 0; i--)
        {
            string url = urls[i];
            history.RemoveAll(item => String.Equals(item, url, StringComparison.OrdinalIgnoreCase));
            history.Insert(0, url);
        }
        ShowHistory();

        string pending = historyPath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(historyPath));
            File.WriteAllLines(pending, history, new UTF8Encoding(false));
            if (File.Exists(historyPath))
                File.Replace(pending, historyPath, null);
            else
                File.Move(pending, historyPath);
            return "";
        }
        catch (IOException) { return "\r\nRepo-Liste konnte nicht gespeichert werden."; }
        catch (UnauthorizedAccessException) { return "\r\nRepo-Liste konnte nicht gespeichert werden."; }
    }

    private void ShowHistory()
    {
        historyLabel.Visible = history.Count > 0;
        for (int i = 0; i < MaxRecent; i++)
        {
            bool show = i < history.Count;
            historyLinks[i].Visible = show;
            if (!show) continue;
            historyLinks[i].Text = RepoPath(history[i]);
            historyLinks[i].Tag = history[i];
            linkHints.SetToolTip(historyLinks[i], history[i]);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) linkHints.Dispose();
        base.Dispose(disposing);
    }

    private void SetBusy(bool value)
    {
        busy = value;
        tabs.Enabled = !value;
        UseWaitCursor = value;
    }

    private void SetStatus(string heading, string message, bool error)
    {
        status.Text = heading;
        status.ForeColor = error ? Danger : Accent;
        detail.Text = message;
        detail.SelectionStart = 0;
        detail.AccessibleDescription = message;
    }
}

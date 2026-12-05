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
    private static readonly Color Canvas = Color.FromArgb(245, 246, 242);
    private static readonly Color Ink = Color.FromArgb(22, 32, 29);
    private static readonly Color Muted = Color.FromArgb(83, 99, 92);
    private static readonly Color Accent = Color.FromArgb(20, 90, 68);

    private readonly TextBox repo = new TextBox();
    private readonly Button install = new Button();
    private readonly LinkLabel login = new LinkLabel();
    private readonly LinkLabel allRepos = new LinkLabel();
    private readonly Label status = new Label();
    private readonly TextBox detail = new TextBox();
    private readonly Panel historyPanel = new Panel();
    private readonly List<string> history = new List<string>();
    private readonly string historyPath;
    private readonly ToolTip linkHints = new ToolTip();
    private bool busy;

    public InstallerWindow(string historyFile = null)
    {
        historyPath = historyFile ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GitHubVST3Installer", "recent-repos.txt");
        Text = "VST3 Installer";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(560, 417);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Font = new Font("Segoe UI", 10f);
        BackColor = Canvas;
        ForeColor = Ink;

        var title = new Label {
            Text = "VST3 Installer", Font = new Font("Segoe UI", 23f, FontStyle.Bold),
            AutoSize = true, Location = new Point(26, 19)
        };
        var subtitle = new Label {
            Text = "Windows-Builds aus GitHub Actions", ForeColor = Muted,
            AutoSize = true, Location = new Point(29, 66)
        };
        var label = new Label {
            Text = "GitHub-Repo-Links · ein Link pro Zeile", AutoSize = true, Location = new Point(29, 109)
        };
        var inputBorder = new Panel {
            BackColor = Color.FromArgb(178, 191, 183), Bounds = new Rectangle(29, 134, 502, 85)
        };
        var inputSurface = new Panel {
            BackColor = Color.White, Bounds = new Rectangle(1, 1, 500, 83)
        };
        repo.AccessibleName = label.Text;
        repo.Multiline = true;
        repo.ScrollBars = ScrollBars.Vertical;
        repo.AcceptsReturn = true;
        repo.Font = new Font("Segoe UI", 11f);
        repo.BorderStyle = BorderStyle.None;
        repo.Bounds = new Rectangle(10, 7, 480, 69);
        inputSurface.Controls.Add(repo);
        inputBorder.Controls.Add(inputSurface);

        install.Text = "Installieren";
        install.Bounds = new Rectangle(29, 232, 140, 38);
        install.FlatStyle = FlatStyle.Flat;
        install.FlatAppearance.BorderSize = 0;
        install.BackColor = Accent;
        install.ForeColor = Color.White;
        install.Font = new Font("Segoe UI Semibold", 10f);
        install.Cursor = Cursors.Hand;
        install.Click += InstallClicked;
        repo.KeyDown += delegate(object control, KeyEventArgs key) {
            if (!key.Control || key.KeyCode != Keys.Enter) return;
            key.SuppressKeyPress = true;
            install.PerformClick();
        };

        login.Text = "Bei GitHub anmelden";
        login.AutoSize = true;
        login.LinkColor = Accent;
        login.ActiveLinkColor = Ink;
        login.Location = new Point(184, 242);
        login.LinkClicked += LoginClicked;

        allRepos.Text = "Repo-Übersicht";
        allRepos.AutoSize = true;
        allRepos.LinkColor = Accent;
        allRepos.ActiveLinkColor = Ink;
        allRepos.Location = new Point(390, 242);
        allRepos.LinkClicked += OpenRepoOverview;

        status.Text = "Bereit";
        status.AutoEllipsis = true;
        status.Bounds = new Rectangle(29, 287, 502, 20);
        status.Font = new Font("Segoe UI Semibold", 10f);
        detail.Text = "Ableton Live vor der Installation schließen.";
        detail.Multiline = true;
        detail.ScrollBars = ScrollBars.Vertical;
        detail.Bounds = new Rectangle(29, 311, 502, 89);
        detail.ReadOnly = true;
        detail.BorderStyle = BorderStyle.None;
        detail.BackColor = Canvas;
        detail.ForeColor = Muted;
        detail.AccessibleName = "Statusdetails";

        historyPanel.Location = new Point(29, 411);
        Controls.AddRange(new Control[] { title, subtitle, label, inputBorder, install, login, allRepos, status, detail, historyPanel });
        LoadHistory();
        ShowHistory();
        Shown += delegate { repo.Focus(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e) {
            if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        };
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
    }

    private sealed class LiveOpenException : Exception
    {
        public LiveOpenException(string message) : base(message) { }
    }


    private string RunInstaller(string url, string cli, string progress, bool batch)
    {
        string worker;
        using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("InstallerWorker.ps1")))
            worker = reader.ReadToEnd();

        var start = PowerShell(worker, false);
        start.EnvironmentVariables["VST3_REPO_URL"] = url;
        start.EnvironmentVariables["VST3_GH_EXE"] = cli;
        start.EnvironmentVariables["VST3_BATCH"] = batch ? "1" : "0";
        var installed = new List<string>();
        var errors = new List<string>();
        var diagnostics = new List<string>();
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

            if (process.ExitCode == 0 && installed.Count > 0) return String.Join(", ", installed);

            string error = errors.Count == 0 ? "Die Installation konnte nicht abgeschlossen werden." : errors[errors.Count - 1];
            if (error.StartsWith("GitHub CLI", StringComparison.Ordinal) && diagnostics.Count > 0)
                error += " " + String.Join(" ", diagnostics.Take(3));
            if (error.StartsWith("ABLETON|", StringComparison.Ordinal))
                throw new LiveOpenException(error.Substring(8));
            if (installed.Count > 0) error += " Bereits installiert: " + String.Join(", ", installed);
            throw new InvalidOperationException(error);
        }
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
            dialog.Controls.AddRange(new Control[] { list, confirm, cancel });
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
            AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96, 96),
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
        const int maxRecent = 5;
        int recentCount = Math.Min(history.Count, maxRecent);
        historyPanel.SuspendLayout();
        while (historyPanel.Controls.Count > 0) historyPanel.Controls[0].Dispose();
        historyPanel.Visible = recentCount > 0;
        float dpi = AutoScaleMode == AutoScaleMode.Dpi ? CurrentAutoScaleDimensions.Height / 96f : 1f;
        Func<int, int> px = value => (int)Math.Round(value * dpi);
        if (recentCount > 0)
        {
            historyPanel.Size = new Size(px(502), px(33 + 26 * recentCount));
            var header = new Label {
                Text = "Letzte Repos", AutoSize = true, Location = new Point(0, px(3)),
                Font = new Font("Segoe UI Semibold", 10f, GraphicsUnit.Point)
            };
            historyPanel.Controls.Add(header);
            for (int i = 0; i < recentCount; i++)
            {
                string url = history[i];
                var link = new LinkLabel {
                    Text = url.Substring("https://github.com/".Length), LinkColor = Accent,
                    ActiveLinkColor = Ink, AutoEllipsis = true, AutoSize = false,
                    Bounds = new Rectangle(0, px(29 + 26 * i), px(502), px(24))
                };
                link.LinkClicked += delegate { SelectRepo(url); };
                linkHints.SetToolTip(link, url);
                historyPanel.Controls.Add(link);
            }
        }
        int height = px(recentCount == 0 ? 417 : 454 + 26 * recentCount);
        ClientSize = new Size(ClientSize.Width, height);
        historyPanel.ResumeLayout();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) linkHints.Dispose();
        base.Dispose(disposing);
    }

    private void SetBusy(bool value)
    {
        busy = value;
        install.Enabled = !value;
        repo.ReadOnly = value;
        login.Enabled = !value;
        allRepos.Enabled = !value;
        historyPanel.Enabled = !value;
        UseWaitCursor = value;
    }

    private void SetStatus(string heading, string message, bool error)
    {
        status.Text = heading;
        status.ForeColor = error ? Color.FromArgb(151, 51, 36) : Accent;
        detail.Text = message;

        detail.AccessibleDescription = message;
    }
}





using System.Diagnostics;
using System.Globalization;

namespace RFactor1VR;

// Replays tab -> Screenshots (ProJict ccf5b048): how many pictures rFactor's Screenshot control saved
// (Screenshots.cs), what takes them, and the profile's screenshot format, which goes into the profile
// only when changed here and on launch. The Modern window's Media -> Screenshots shows the pictures.
internal sealed partial class MainForm
{
    private readonly Label shotsSummary = TextLabel("");
    private readonly Label shotsHowTo = TextLabel("");
    private readonly ComboBox shotFormat = Combo("ScreenshotFormat");
    private readonly Button openShotsFolder = Button("Open folder", "OpenScreenshotFolder");
    private readonly Button openNewestShot = Button("Open the newest", "OpenNewestScreenshot");
    private readonly Button neuralShot = Button("DLSS 5 copy…", "NeuralScreenshot");
    private string? screenshotsFolder;
    private ScreenshotFile? newestShot;
    private int screenshotsVersion;
    private int? shotFormatProfile; // as the profile has it

    private void BuildScreenshotsSection(Control page)
    {
        Section(page, "Screenshots");
        shotsSummary.Name = "ScreenshotsSummary";
        shotsHowTo.Name = "ScreenshotsHowTo";
        page.Controls.Add(shotsSummary);
        page.Controls.Add(shotsHowTo);
        foreach (var (value, label) in Screenshots.Formats) shotFormat.Items.Add(new Option(value.ToString(CultureInfo.InvariantCulture), label));
        shotFormat.AccessibleName = "Save screenshots as";
        Field(page, "Save them as", shotFormat);
        page.Controls.Add(Row(openShotsFolder, openNewestShot, neuralShot));
        page.Controls.Add(Hint("The format is the profile's (rFactor's \"Screenshot File Type\"), written into it when you launch if you changed it here. " +
                               "The Modern interface's Media → Screenshots shows the pictures."));
        openShotsFolder.Click += (_, _) =>
        {
            if (screenshotsFolder is not { } folder) return;
            try
            {
                Directory.CreateDirectory(folder); // rFactor makes it with the first screenshot
                var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                start.ArgumentList.Add(folder);
                Process.Start(start)?.Dispose();
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) { notice.Text = error.Message; }
        };
        openNewestShot.Click += (_, _) =>
        {
            if (newestShot is not { } shot) return;
            try { Process.Start(new ProcessStartInfo(shot.Path) { UseShellExecute = true })?.Dispose(); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { notice.Text = "The screenshot could not be opened: " + error.Message; }
        };
        neuralShot.Click += (_, _) =>
        {
            using var input = new OpenFileDialog { Title = "Choose a screenshot", InitialDirectory = screenshotsFolder ?? "",
                Filter = "Screenshots|*.jpg;*.jpeg;*.png;*.bmp", RestoreDirectory = true };
            if (input.ShowDialog(this) != DialogResult.OK || EditNeural(input.FileName) is not { } copy) return;
            notice.Text = "Saved " + copy;
            LoadScreenshots();
        };
        openShotsFolder.Enabled = openNewestShot.Enabled = neuralShot.Enabled = false;
    }

    private void LoadScreenshots() => _ = LoadScreenshotsAsync();

    private async Task LoadScreenshotsAsync()
    {
        var version = ++screenshotsVersion;
        var game = SelectedInstall();
        var folder = game is null || Installations.Problem(game) is not null ? null : Screenshots.Folder(game);
        var found = new List<ScreenshotFile>();
        if (folder is not null)
        {
            try { found = await Task.Run(() => Screenshots.Load(folder)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        if (WindowClosing || version != screenshotsVersion) return;
        screenshotsFolder = folder;
        newestShot = found.FirstOrDefault();
        shotsSummary.Text = folder is null ? "Choose an rFactor install on the Drive tab." : Screenshots.Summary(found.Count, found.Sum(s => s.Size)) + "  In " + folder;
        shotsHowTo.Text = Screenshots.HowTo(Screenshots.Control(game, Selected(profile)));
        openShotsFolder.Enabled = folder is not null;
        openNewestShot.Enabled = newestShot is not null;
        neuralShot.Enabled = folder is not null;
    }

    private void LoadScreenshotSettings()
    {
        shotFormatProfile = SelectedInstall() is { } game && Selected(profile) is { } driver ? Screenshots.FileType(Installations.PlayerFilePath(game, driver)) : null;
        shotFormat.Enabled = shotFormatProfile is not null;
        if (shotFormatProfile is not { } value || !SelectValue(shotFormat, Screenshots.Same(value).ToString(CultureInfo.InvariantCulture))) shotFormat.SelectedIndex = -1;
    }

    private Dictionary<string, string> ScreenshotChanges() =>
        Screenshots.Changes(int.TryParse(Selected(shotFormat), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null, shotFormatProfile);

    // Self-tests.
    internal async Task<(string Summary, string HowTo, bool Newest)> LoadScreenshotsForTest()
    {
        await LoadScreenshotsAsync();
        return (shotsSummary.Text, shotsHowTo.Text, openNewestShot.Enabled);
    }

    internal void ChooseScreenshotFormatForTest(int value) => SelectValue(shotFormat, value.ToString(CultureInfo.InvariantCulture));
}

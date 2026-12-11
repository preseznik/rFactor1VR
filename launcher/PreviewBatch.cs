namespace RFactor1VR;

internal sealed record PreviewCar(string Path, string Label, PreviewSource Source);

internal sealed class PreviewBatch(string game, string profile, string track, DriveContent content, Choices choices,
    PreviewCar[] cars, bool missingOnly) : IDisposable
{
    public readonly string Game = game, Profile = profile, Track = track;
    public readonly DriveContent Content = content;
    public readonly Choices Choices = choices;
    public readonly PreviewCar[] Cars = cars;
    public readonly bool MissingOnly = missingOnly;
    public readonly List<string> Failures = [];
    public int Index, Saved, Skipped;
    public DateTime Started;
    public string Id { get; } = "rFactor1VR-" + Guid.NewGuid().ToString("N");
    private EventWaitHandle? cancel;
    public bool Stop => cancel?.WaitOne(0) == true;
    public void Cancel() => cancel?.Set();
    public SessionRequest Prepare(SessionRequest request)
    {
        cancel ??= new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\" + Id);
        return request with { PreviewId = Id };
    }
    public string Progress => (Stop ? "Cancelling" : "Capturing") +
        $" car {Index + 1} of {Cars.Length} · {Cars[Index].Label}";
    public void Dispose() => cancel?.Dispose();

    internal static PreviewCar[] Missing(DriveContent catalog, string game, CancellationToken token) =>
        catalog.Cars(DriveContent.QuickDrive).Select(x =>
        {
            token.ThrowIfCancellationRequested();
            var source = catalog.Preview(x.Path, false);
            return source is not null && !source.HasPreview(game) ? new PreviewCar(x.Path, x.Label, source) : null;
        }).OfType<PreviewCar>().ToArray();
}

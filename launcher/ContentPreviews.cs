using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace RFactor1VR;

internal sealed record PreviewSource(string ContentPath, bool IsTrack, string? Team = null)
{
    internal string? ArchivedImage { get; init; }
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".tga", ".bmp"];

    internal string OverridePath(string game)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ContentPath.ToUpperInvariant())));
        return Path.Combine(Installations.DataFolder(game), "previews", key + ".png");
    }

    public Image? Load(string game)
    {
        var directory = Path.GetDirectoryName(ContentPath)!;
        var stem = Path.GetFileNameWithoutExtension(ContentPath);
        var names = IsTrack
            ? new[] { stem + "_preview", stem + "preview", stem + "_loading", stem + "loading", stem + "thmb", stem + "_thumb", stem + "mini", "preview" }
            : new[] { stem + "_preview", stem + "preview", stem + "_thumb", stem + "thmb", stem + "mini", stem + "_showroom", stem + "_icon", stem + "icon", stem, "preview" };
        if (Directory.Exists(directory) && Directory.EnumerateFiles(directory, IsTrack ? "*.gdb" : "*.veh").Skip(1).Any())
            names = names[..^1]; // A shared preview cannot identify a particular entry in a multi-car folder.
        if (!string.IsNullOrWhiteSpace(Team) && Team.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
            names = [.. names, Team + "icon"];

        foreach (var file in new[] { OverridePath(game) }.Concat(names.SelectMany(n => Extensions.Select(e => Path.Combine(directory, n + e)))))
        {
            if (!File.Exists(file)) continue;
            try { return Read(file); }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or ExternalException) { }
        }
        if (ArchivedImage is { } path && File.Exists(path)) return Read(path);
        return null;
    }

    internal bool HasPreview(string game)
    {
        using var present = Load(game);
        return present is not null;
    }

    // The car in a showroom frame: the spinner is on the right of the stock main menu, under its money
    // buttons (which end at 31 % of the height). Leave the menu's title and controls out, and start just
    // under the buttons: a saloon's roof reaches up to 32 %. 512x264 of a 640x480 frame.
    internal static Rectangle ShowroomCrop(int width, int height) =>
        new(width / 5, height * 5 / 16, width * 4 / 5, height * 11 / 20);

    internal void Import(string game, string path, bool showroom = false, bool replace = true)
    {
        using var image = Read(path);
        using var crop = showroom ? image.Clone(ShowroomCrop(image.Width, image.Height), PixelFormat.Format32bppPArgb) : null;
        var target = OverridePath(game);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            (crop ?? image).Save(temporary, ImageFormat.Png);
            File.Move(temporary, target, replace);
        }
        finally { File.Delete(temporary); }
    }

    internal static Bitmap Read(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length is < 18 or > 32 * 1024 * 1024) throw new InvalidDataException("Invalid or oversized preview image.");
        if (Path.GetExtension(file).Equals(".tga", StringComparison.OrdinalIgnoreCase)) return ReadTga(stream);

        Image decoded;
        try { decoded = Image.FromStream(stream); }
        catch (OutOfMemoryException error) { throw new InvalidDataException("Invalid or unsupported preview image.", error); }
        using var image = decoded;
        CheckDimensions(image.Width, image.Height);
        var scale = Math.Min(1, 1500d / Math.Max(image.Width, image.Height));
        var bitmap = new Bitmap(Math.Max(1, (int)(image.Width * scale)), Math.Max(1, (int)(image.Height * scale)), PixelFormat.Format32bppPArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.DrawImage(image, 0, 0, bitmap.Width, bitmap.Height);
        return bitmap;
    }

    // gMotor previews often use uncompressed or run-length encoded true-colour TGA.
    private static Bitmap ReadTga(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
        var idLength = reader.ReadByte();
        var map = reader.ReadByte();
        var type = reader.ReadByte();
        stream.Position = 12;
        var width = reader.ReadUInt16();
        var height = reader.ReadUInt16();
        var depth = reader.ReadByte();
        var descriptor = reader.ReadByte();
        if (map != 0 || type is not (2 or 10) || depth is not (24 or 32))
            throw new InvalidDataException("This preview uses an unsupported TGA format.");
        CheckDimensions(width, height);
        stream.Position = 18 + idLength;
        var pixels = new int[width * height];
        int ColorAt()
        {
            var rgb = reader.ReadByte() | (reader.ReadByte() << 8) | (reader.ReadByte() << 16);
            var alpha = depth == 32 ? reader.ReadByte() : byte.MaxValue;
            return rgb | ((descriptor & 15) == 0 ? 255 : alpha) << 24;
        }
        for (var index = 0; index < pixels.Length;)
        {
            var packet = type == 10 ? reader.ReadByte() : 0;
            var count = (packet & 127) + 1;
            if (count > pixels.Length - index) throw new InvalidDataException("Invalid TGA pixel packet.");
            var repeat = (packet & 128) != 0;
            var color = ColorAt();
            for (var offset = 0; offset < count; ++offset, ++index)
            {
                if (offset > 0 && !repeat) color = ColorAt();
                var (row, column) = Math.DivRem(index, width);
                if ((descriptor & 32) == 0) row = height - 1 - row;
                if ((descriptor & 16) != 0) column = width - 1 - column;
                pixels[row * width + column] = color;
            }
        }
        var image = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var data = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var row = 0; row < height; ++row)
                Marshal.Copy(pixels, row * width, data.Scan0 + row * data.Stride, width);
        }
        finally { image.UnlockBits(data); }
        return image;
    }

    private static void CheckDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 || (long)width * height > 16_000_000)
            throw new InvalidDataException("Preview dimensions are too large.");
    }
}

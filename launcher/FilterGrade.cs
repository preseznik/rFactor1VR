using System.Globalization;
using System.Numerics;

namespace RFactor1VR;

// Display-referred RGB. The preset carries a 16³ (legacy), 32³ or 64³ RGB cube, never an external filename.
// Bake both looks once per session into two stacked BGRA strips for shader model 3.
internal sealed class FilterGrade
{
    private readonly int size;
    internal static int Dimension(string? lut) => lut?.Length switch
    {
        16*16*16*4 => 16, 32*32*32*4 => 32, 64*64*64*4 => 64, _ => 0
    };
    private readonly FilterLook look;
    private readonly Vector3[]? cube;
    private readonly Vector3 balance;
    private readonly float sin, cos;
    private static readonly Vector3 Axis = Vector3.Normalize(Vector3.One);
    private static readonly Vector3 Luma = new(.2126f, .7152f, .0722f);

    internal FilterGrade(FilterLook look, string? lut)
    {
        this.look = look;
        size = Dimension(lut);
        if (lut != null) cube = Decode(lut);
        (sin, cos) = MathF.SinCos(look.Hue * MathF.PI / 180);
        // Relative black-body radiance at representative red, green and blue
        // wavelengths, normalised to neutral at 6500 K and display encoded.
        float Ratio(float nm) => (MathF.Exp(14387769f / (nm * 6500)) - 1) /
                                 (MathF.Exp(14387769f / (nm * look.Kelvin)) - 1);
        var green = Ratio(550);
        balance = new(MathF.Pow(Ratio(610) / green, 1/2.2f), 1, MathF.Pow(Ratio(460) / green, 1/2.2f));
    }

    internal Vector3 Map(Vector3 c)
    {
        c *= balance;
        float y = Math.Clamp(Vector3.Dot(Luma, c), 0, 1);
        float shadow = (1-y)*(1-y), light = y*y;
        c += new Vector3((shadow * look.Shadows + light * look.Highlights) * .0018f);
        float split = (shadow * look.ShadowTint + light * look.LightTint) * .0012f;
        c += new Vector3(split, 0, -split);
        float range = Math.Max(c.X, Math.Max(c.Y, c.Z)) - Math.Min(c.X, Math.Min(c.Y, c.Z));
        c = Vector3.Lerp(new(Vector3.Dot(Luma,c)), c, 1 + look.Vibrance/100f * (1-Math.Min(1, range)));
        if (look.Hue != 0)
            c = c*cos + Vector3.Cross(Axis,c)*sin + Axis*Vector3.Dot(Axis,c)*(1-cos);
        if (look.Sepia != 0)
            c = Vector3.Lerp(c, new Vector3(1.2f,1.04f,.81f)*Vector3.Dot(c,Luma), look.Sepia/100f);
        c = Vector3.Clamp(c, Vector3.Zero, Vector3.One);
        return cube == null ? c : Vector3.Lerp(c, Sample(cube, size, c), look.LutMix/100f);
    }

    internal static byte[] Atlas(FilterPreset preset)
    {
        preset.Validate();
        int n = Dimension(preset.Lut) == 64 ? 64 : 32;
        var pixels = new byte[2*n*n*n*4];
        int index = 0;
        foreach (var look in new[] {preset.Day, preset.Night})
        {
            var grade = new FilterGrade(look, preset.Lut);
            for (int g = 0; g < n; ++g)
                for (int b = 0; b < n; ++b)
                    for (int r = 0; r < n; ++r)
                    {
                        var c = grade.Map(new Vector3(r,g,b)/(n-1));
                        pixels[index++] = Byte(c.Z);
                        pixels[index++] = Byte(c.Y);
                        pixels[index++] = Byte(c.X);
                        pixels[index++] = 255;
                    }
        }
        // Alpha is unused by the RGB lookup. Pack the 128x128 mask at the start of the atlas.
        if (preset.Day.Dirt > 0 || preset.Night.Dirt > 0)
        {
            var dirt = DecodeDirt(preset.DirtMap);
            for (int i = 0; i < dirt.Length; i++) pixels[4*i+3] = dirt[i];
        }
        return pixels;
    }

    internal static string ReadDirt(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 16*1024*1024) throw new IOException("Choose a lens mask smaller than 16 MB.");
        try
        {
            using var image = Image.FromStream(file);
            if ((long)image.Width*image.Height > 32_000_000) throw new IOException("Choose a smaller lens mask.");
            using var small = new Bitmap(image, 128, 128);
            var mask = new byte[128*128];
            for (int i = 0; i < mask.Length; ++i)
            {
                var c = small.GetPixel(i%128, i/128);
                mask[i] = (byte)((54*c.R + 183*c.G + 19*c.B)*c.A/(255*256));
            }
            return Convert.ToBase64String(mask);
        }
        catch (Exception e) when (e is ArgumentException or OutOfMemoryException)
        { throw new IOException("Choose a valid lens mask image.", e); }
    }

    internal static byte[] DecodeDirt(string? value)
    {
        var mask = new byte[128*128];
        if (value != null)
        {
            if (!Convert.TryFromBase64String(value, mask, out int used) || used != mask.Length)
                throw new IOException("Invalid embedded lens mask.");
            return mask;
        }
        var random = new Random(721);
        for (int i = 0; i < 320; i++)
        {
            int cx = random.Next(128), cy = random.Next(128), r = random.Next(1, 5);
            for (int y = Math.Max(0,cy-r); y <= Math.Min(127,cy+r); ++y)
                for (int x = Math.Max(0,cx-r); x <= Math.Min(127,cx+r); ++x)
                {
                    float w = 1f - ((x-cx)*(x-cx)+(y-cy)*(y-cy))/(float)(r*r);
                    mask[y*128+x] = Math.Max(mask[y*128+x], Byte(w*.65f));
                }
        }
        return mask;
    }

    private static byte Byte(float v) => (byte)(Math.Clamp(v,0,1)*255 + .5f);

    internal static Vector3[] Decode(string encoded)
    {
        var n = Dimension(encoded);
        var bytes = new byte[n*n*n*3];
        if (n == 0 || encoded.Length != bytes.Length/3*4 || !Convert.TryFromBase64String(encoded, bytes, out int used) || used != bytes.Length)
            throw new IOException("Invalid embedded colour table. Import a new 3D .cube file.");
        var result = new Vector3[bytes.Length/3];
        for (int i = 0; i < result.Length; ++i)
            result[i] = new Vector3(bytes[i*3],bytes[i*3+1],bytes[i*3+2])/255;
        return result;
    }

    // Standard .cube order has red moving fastest, then green, then blue.
    private static Vector3 Sample(Vector3[] data, int n, Vector3 c)
    {
        var pos = Vector3.Clamp(c, Vector3.Zero, Vector3.One)*(n-1);
        var r = Math.Min(n-2,(int)pos.X);
        var g = Math.Min(n-2,(int)pos.Y);
        var b = Math.Min(n-2,(int)pos.Z);
        int offset = r + n*(g + n*b);
        Vector3 Row(int i) => Vector3.Lerp(data[i],data[i+1],pos.X-r);
        Vector3 Slice(int i) => Vector3.Lerp(Row(i),Row(i+n),pos.Y-g);
        return Vector3.Lerp(Slice(offset),Slice(offset+n*n),pos.Z-b);
    }

    internal static string ImportTable(string file, int quality = 32)
    {
        if (Path.GetExtension(file).Equals(".cube", StringComparison.OrdinalIgnoreCase)) return ImportCube(file,quality);
        using var stream = File.OpenRead(file);
        return ImportPng(stream,quality);
    }

    // AC strip layout is R across, G down and B in successive square tiles.
    internal static string ImportPng(Stream stream, int quality)
    {
        Span<byte> header = stackalloc byte[24];
        if (stream.Length > 4*1024*1024 || stream.Read(header) != 24 ||
            !header[..8].SequenceEqual(new byte[] { 137,80,78,71,13,10,26,10 }) ||
            !header[12..16].SequenceEqual("IHDR"u8)) throw new IOException("Invalid PNG colour table.");
        int n = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..]);
        if (n is < 2 or > 65 || System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..]) != n*n)
            throw new IOException("Choose a horizontal PNG colour strip with 2 to 65 square tiles.");
        stream.Position = 0;
        try
        {
            using var image = new Bitmap(stream);
            if (image.Width != n*n || image.Height != n) throw new IOException("Inconsistent PNG dimensions.");
            var data = new Vector3[n*n*n];
            for (int b = 0; b < n; b++)
                for (int g = 0; g < n; g++)
                    for (int r = 0; r < n; r++)
                    {
                        var c = image.GetPixel(b*n+r,g);
                        data[r+n*(g+n*b)] = new Vector3(c.R,c.G,c.B)/255;
                    }
            return Encode(data,n,Vector3.Zero,Vector3.One,quality);
        }
        catch (Exception e) when (e is ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        { throw new IOException("Unreadable PNG colour table.", e); }
    }

    internal static string ImportCube(string file, int quality = 32)
    {
        using var input = File.OpenRead(file);
        if (input.Length > 16*1024*1024) throw new IOException("Colour tables can be at most 16 MB.");
        using var reader = new StreamReader(input);
        int size = 0, count = 0;
        Vector3[] data = [];
        Vector3 low = Vector3.Zero, high = Vector3.One;
        static IOException Invalid() => new("Choose a complete 3D .cube table with 2 to 65 samples per axis and a valid input range.");
        static float Number(string token) => float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            && float.IsFinite(v) && Math.Abs(v) <= 65504 ? v : throw Invalid();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 4096) throw Invalid();
            var t = line.Split('#',2)[0].Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if (t.Length == 0 || t[0] == "TITLE") continue;
            if (t[0] == "LUT_3D_SIZE")
            {
                if (size != 0 || t.Length != 2 || !int.TryParse(t[1], out size) || size is < 2 or > 65) throw Invalid();
                data = new Vector3[size*size*size];
            }
            else if (t.Length == 3 && t[0] == "LUT_3D_INPUT_RANGE" && count == 0)
            {
                low = new(Number(t[1]));
                high = new(Number(t[2]));
            }
            else if (t.Length == 4 && (t[0] is "DOMAIN_MIN" or "DOMAIN_MAX") && count == 0)
            {
                var domain = new Vector3(Number(t[1]),Number(t[2]),Number(t[3]));
                if (t[0] == "DOMAIN_MIN") low = domain;
                else high = domain;
            }
            else if (t.Length == 3 && count < data.Length)
                data[count++] = new(Number(t[0]),Number(t[1]),Number(t[2]));
            else throw Invalid();
        }
        if (size == 0 || count != data.Length || high.X <= low.X || high.Y <= low.Y || high.Z <= low.Z) throw Invalid();
        return Encode(data,size,low,high,quality);
    }

    private static string Encode(Vector3[] data, int size, Vector3 low, Vector3 high, int quality)
    {
        if (quality is not (32 or 64)) throw new IOException("Choose 32 or 64 samples.");
        var bytes = new byte[quality*quality*quality*3];
        int index = 0;
        for (int b = 0; b < quality; ++b)
            for (int g = 0; g < quality; ++g)
                for (int r = 0; r < quality; ++r)
                {
                    var c = Sample(data, size, (new Vector3(r,g,b)/(quality-1)-low)/(high-low));
                    bytes[index++] = Byte(c.X);
                    bytes[index++] = Byte(c.Y);
                    bytes[index++] = Byte(c.Z);
                }
        return Convert.ToBase64String(bytes);
    }
}

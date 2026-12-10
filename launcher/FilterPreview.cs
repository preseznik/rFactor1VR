using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace RFactor1VR;

// Small, display-encoded still image. Match filters.hlsl, using the settled exposure
// because a screenshot has no frame history. Never modify the player's screenshot.
internal sealed class FilterPreview : IDisposable
{
    private readonly int width, height, smallWidth, smallHeight;
    private readonly Vector3[] source, bright, blur, wide;
    private readonly int[] pixels;
    private readonly float meanLog, centreLog, highlights;
    private static readonly Vector3 Luma = new(.2126f, .7152f, .0722f);
    internal Bitmap Original { get; }
    internal Bitmap Processed { get; }

    internal FilterPreview(Image input)
    {
        var scale = Math.Min(1, Math.Min(800f / input.Width, 540f / input.Height));
        width = Math.Max(1, (int)(input.Width * scale));
        height = Math.Max(1, (int)(input.Height * scale));
        smallWidth = (width + 3) / 4;
        smallHeight = (height + 3) / 4;
        Original = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        Processed = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(Original)) g.DrawImage(input, 0, 0, width, height);
        pixels = new int[width * height];
        var data = Original.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try { Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
        finally { Original.UnlockBits(data); }
        source = Array.ConvertAll(pixels, c => new Vector3((c >> 16) & 255, (c >> 8) & 255, c & 255) / 255);
        bright = new Vector3[smallWidth * smallHeight];
        blur = new Vector3[bright.Length];
        wide = new Vector3[bright.Length];
        for (int y = 0; y < 16; ++y)
            for (int x = 0; x < 16; ++x)
            {
                var c = Sample(source, width, height, (x + .5f) * width / 16 - .5f, (y + .5f) * height / 16 - .5f);
                var level = Vector3.Dot(Luma, c);
                var log = MathF.Log2(MathF.Max(.0625f, level)) / 256;
                meanLog += log;
                centreLog += log * (x is >= 4 and < 12 && y is >= 4 and < 12 ? 2.4f : -.8f);
                highlights += Math.Clamp((level-.72f)*4, 0, 1) / 256;
            }
    }

    private static Vector3 Sample(Vector3[] data, int w, int h, float x, float y)
    {
        x = Math.Clamp(x, 0, w - 1);
        y = Math.Clamp(y, 0, h - 1);
        int l = (int)x, r = Math.Min(l + 1, w - 1), t = (int)y * w, b = Math.Min(t + w, data.Length - w);
        return Vector3.Lerp(Vector3.Lerp(data[t+l], data[t+r], x-l), Vector3.Lerp(data[b+l], data[b+r], x-l), y-(int)y);
    }

    private void Bloom(FilterLook v)
    {
        for (int y = 0; y < smallHeight; ++y)
            for (int x = 0; x < smallWidth; ++x)
            {
                Vector3 c = default;
                for (int j = 0; j < 4; ++j)
                    for (int i = 0; i < 4; ++i)
                        c += source[Math.Min(y*4+j, height-1)*width + Math.Min(x*4+i, width-1)];
                c /= 16;
                var a = Math.Clamp((Vector3.Dot(c,Luma)*100 - v.Threshold + v.Knee) / (2*v.Knee), 0, 1);
                bright[y*smallWidth+x] = c * (a*a*(3-2*a));
            }
        void Pass(Vector3[] from, Vector3[] to, float dx, float dy)
        {
            for (int y = 0; y < smallHeight; ++y)
                for (int x = 0; x < smallWidth; ++x)
                {
                    Vector3 Tap(float offset) => Sample(from, smallWidth, smallHeight, x + dx*offset, y + dy*offset);
                    int i = y*smallWidth+x;
                    to[i] = from[i]*.227027f + (Tap(1.384615f)+Tap(-1.384615f))*.316216f +
                            (Tap(3.230769f)+Tap(-3.230769f))*.070270f;
                }
        }
        Pass(bright, blur, v.Spread / 100f, 0);
        Pass(blur, bright, 0, v.Spread / 100f);
        if (v.Halo > 0)
        {
            Pass(bright, blur, v.Spread * .03f, 0);
            Pass(blur, wide, 0, v.Spread * .03f);
        }
    }

    internal void Render(FilterLook v, string? lut = null)
    {
        v.Validate();
        bool glow = v.Bloom > 0 || v.Glare > 0 || v.Halo > 0;
        if (glow) Bloom(v);
        var grade = v.NeedsGrade || lut != null ? new FilterGrade(v, lut) : null;
        float ev = v.Bias / 100f;
        if (v.Auto)
        {
            float auto = 2.2f * (MathF.Log2(v.Target/100f) - meanLog - centreLog*v.Centre/100);
            auto -= v.Protect/100f * Math.Min(1,highlights*4) * Math.Max(0,auto+.35f);
            ev += Math.Clamp(auto, v.MinEV/100f, v.MaxEV/100f);
        }
        var gain = MathF.Pow(2, ev/2.2f) *
                   Vector3.Lerp(Vector3.One, new Vector3(v.Red, v.Green, v.Blue)/255, v.Tint/100f);
        float Tone(float c)
        {
            c = (c*100-v.Black)/(v.White-v.Black);
            float high = Math.Max(0, c-.65f);
            c += v.Filmic/100f * (high/(1+high/.35f) - high);
            return MathF.Pow(Math.Clamp(c, 0, 1), 100f/v.Gamma);
        }
        static int Channel(float c) => (int)(255 * Math.Clamp(c,0,1) + .5f);
        for (int y = 0; y < height; ++y)
            for (int x = 0; x < width; ++x)
            {
                var i = y*width+x;
                var c = source[i];
                if (v.Sharpness > 0)
                {
                    var n = (source[x > 0 ? i-1 : i] + source[x+1 < width ? i+1 : i] +
                             source[y > 0 ? i-width : i] + source[y+1 < height ? i+width : i]) / 4;
                    c += Vector3.Clamp((c-n)*(v.Sharpness/100f), new(-.12f), new(.12f));
                }
                if (glow)
                {
                    float u = (x+.5f)*smallWidth/width-.5f, t = (y+.5f)*smallHeight/height-.5f;
                    Vector3 Tap(float dx) => Sample(bright,smallWidth,smallHeight,u+dx,t);
                    var light = v.Bloom/100f * Tap(0);
                    if (v.Halo > 0) light += v.Halo/100f * Sample(wide,smallWidth,smallHeight,u,t);
                    if (v.Glare > 0) light += v.Glare/100f * (.32f*(Tap(3)+Tap(-3)) +
                        .13f*(Tap(6)+Tap(-6)) + .05f*(Tap(12)+Tap(-12)));
                    c += light * new Vector3(1+v.GlowWarmth/200f,1,1-v.GlowWarmth/200f) *
                         (Vector3.One - Vector3.Clamp(c, Vector3.Zero, Vector3.One));
                }
                var warmth = v.Temperature / 400f * (2 * Math.Clamp(Vector3.Dot(c, Luma), 0, 1) - .7f);
                c *= gain * new Vector3(1 + warmth, 1, 1 - warmth);
                c = Vector3.Lerp(new Vector3(Vector3.Dot(c,Luma)), c, v.Saturation/100f);
                c = (c - new Vector3(.5f))*(v.Contrast/100f) + new Vector3(.5f + v.Brightness/500f);
                c = new(Tone(c.X),Tone(c.Y),Tone(c.Z));
                if (grade != null) c = grade.Map(c);
                if (v.Vignette > 0)
                {
                    float u = (x+.5f)*2/width-1, t = (y+.5f)*2/height-1;
                    float f = Math.Clamp((u*u+t*t-.18f)/1.62f,0,1);
                    c *= 1 - v.Vignette/100f * f*f*(3-2*f);
                }
                pixels[i] = Channel(c.X) << 16 | Channel(c.Y) << 8 | Channel(c.Z);
            }
        var data = Processed.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try { Marshal.Copy(pixels, 0, data.Scan0, pixels.Length); }
        finally { Processed.UnlockBits(data); }
    }

    public void Dispose() { Original.Dispose(); Processed.Dispose(); }
}

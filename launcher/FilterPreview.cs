using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace RFactor1VR;

// Small, display-encoded still image. Match filters.hlsl, using the settled exposure
// because a screenshot has no frame history. Never modify the player's screenshot.
internal sealed class FilterPreview : IDisposable
{
    private readonly int width, height, smallWidth, smallHeight;
    private readonly Vector3[] source, reduced, bright, blur, wide;
    private readonly int[] pixels;
    private static readonly Vector3 Luma = new(.2126f, .7152f, .0722f);
    private static readonly ParallelOptions Workers = new() { MaxDegreeOfParallelism = 4 };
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
        reduced = new Vector3[bright.Length];
        blur = new Vector3[bright.Length];
        wide = new Vector3[bright.Length];
        // The four bilinear taps of Highlights never change for this photograph.
        for (int y = 0; y < smallHeight; ++y)
            for (int x = 0; x < smallWidth; ++x)
            {
                float u = (x+.5f)*width/smallWidth-.5f, t = (y+.5f)*height/smallHeight-.5f;
                Vector3 Tap(float dx, float dy) => Sample(source,width,height,u+dx,t+dy);
                reduced[y*smallWidth+x] = (Tap(-1,-1)+Tap(-1,1)+Tap(1,-1)+Tap(1,1))*.25f;
            }
    }

    private float Meter(FilterLook v)
    {
        float w = v.MeterWidth/100f, h = v.MeterHeight/100f;
        float cx = .5f + Math.Clamp(v.MeterX/100f,(w-1)*.5f,(1-w)*.5f);
        float cy = .5f + Math.Clamp(v.MeterY/100f,(h-1)*.5f,(1-h)*.5f);
        float meanLog = 0, highlights = 0;
        // Stills retain the exposure window and percentile trims but have no near/sky mask.
        if (v.Histogram != 0)
        {
            Span<float> bins = stackalloc float[256];
            bins.Clear();
            float total = 0;
            for (int y=0; y<32; y++)
                for (int x=0; x<64; x++)
                {
                    float u=(x+.5f)/64, t=(y+.5f)/32;
                    float dx=Math.Abs((u-cx)/w), dy=Math.Abs((t-cy)/h);
                    if (dx>.5f || dy>.5f) continue;
                    float weight = 1+v.Centre/100f*(dx<.25f && dy<.25f ? 2.4f : -.8f);
                    int bin = (int)Math.Clamp(Vector3.Dot(source[(int)(t*height)*width+(int)(u*width)],Luma)*255+.5f,0,255);
                    bins[bin]+=weight;
                    total+=weight;
                }
            float first=total*v.TrimLow/100, last=total*(1-v.TrimHigh/100f), n=0;
            for (int i=0; i<256; i++)
            {
                float end=n+bins[i];
                float weight=Math.Max(0,Math.Min(last,end)-Math.Max(first,n))/(last-first);
                n=end;
                meanLog+=MathF.Log2(Math.Max(.0625f,i/255f))*weight;
                highlights+=Math.Clamp((i/255f-.72f)*4,0,1)*weight;
            }
        }
        else
        for (int y = 0; y < 16; ++y)
            for (int x = 0; x < 16; ++x)
            {
                var c = Sample(source,width,height,(cx+(x-7.5f)*w/16)*width-.5f,(cy+(y-7.5f)*h/16)*height-.5f);
                var level = Vector3.Dot(Luma, c);
                float weight = x is >= 4 and < 12 && y is >= 4 and < 12 ? 2.4f : -.8f;
                meanLog += MathF.Log2(MathF.Max(.0625f, level)) * (1 + weight*v.Centre/100) / 256;
                highlights += Math.Clamp((level-.72f)*4, 0, 1) / 256;
            }
        float ev = 2.2f * (MathF.Log2(v.Target/100f) - meanLog);
        ev -= v.Protect/100f * Math.Min(1,highlights*4) * Math.Max(0,ev+.35f);
        return Math.Clamp(ev,v.MinEV/100f,v.MaxEV/100f);
    }

    private static float Smooth(float lo, float hi, float value)
    {
        var f = Math.Clamp((value-lo)/(hi-lo),0,1);
        return f*f*(3-2*f);
    }

    private static Vector3 Sample(Vector3[] data, int w, int h, float x, float y)
    {
        x = Math.Clamp(x, 0, w - 1);
        y = Math.Clamp(y, 0, h - 1);
        int l = (int)x, r = Math.Min(l + 1, w - 1), t = (int)y * w, b = Math.Min(t + w, data.Length - w);
        return Vector3.Lerp(Vector3.Lerp(data[t+l], data[t+r], x-l), Vector3.Lerp(data[b+l], data[b+r], x-l), y-(int)y);
    }

    private void Bloom(FilterLook v, float ev)
    {
        float thresholdGain = MathF.Pow(2,Math.Clamp(ev,-2,2)*v.GlowResponse/220f);
        for (int i=0; i<reduced.Length; ++i)
            bright[i] = reduced[i] * Smooth(v.Threshold-v.Knee,v.Threshold+v.Knee,Vector3.Dot(reduced[i],Luma)*100*thresholdGain);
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
        if (v.Halo + v.Diffusion + v.Halation > 0)
        {
            Pass(bright, blur, v.Spread * .03f, 0);
            Pass(blur, wide, 0, v.Spread * .03f);
        }
    }

    // Reuse the blur scratch buffer for the combined quarter-resolution light. Compute the
    // star offsets once, so even an eight-blade lens needs no trigonometry in the pixel loop.
    private void Lens(FilterLook v, string? dirtMap)
    {
        float aspect = (float)width/height;
        var taps = new Vector3[v.Star == 0 ? 0 : v.StarBlades*5];
        for (int i=0; i<taps.Length; ++i)
        {
            var (sin,cos) = MathF.SinCos(v.Rotation*MathF.PI/180+MathF.Tau*(i/5)/v.StarBlades);
            int k = i%5+1;
            float step = (.005f+.047f*v.StarLength/100)*k*.2f;
            taps[i] = new(cos*step*smallWidth/aspect,sin*step*smallHeight,(6-k)/15f*v.Star*.018f/v.StarBlades);
        }
        var dirt = v.Dirt > 0 ? FilterGrade.DecodeDirt(dirtMap) : null;
        var warmth = new Vector3(1+v.GlowWarmth/200f,1,1-v.GlowWarmth/200f);
        float glareStep = 12f*smallWidth/width;
        Parallel.For(0,smallHeight,Workers,y =>
        {
            for (int x=0; x<smallWidth; ++x)
            {
                int i = y*smallWidth+x;
                float u = (x+.5f)/smallWidth, t = (y+.5f)/smallHeight;
                float dx = u-.5f, dy = t-.5f;
                Vector3 Tap(float px, float py) => Sample(bright,smallWidth,smallHeight,px,py);
                Vector3 flare = default;
                foreach (var tap in taps)
                {
                    float a=x+tap.X, b=y+tap.Y, soft=.0009f*v.Softness, spread=.001f*v.Dispersion;
                    var star=Tap(a,b);
                    if (soft>0) star=star*.5f+(Tap(a-soft*tap.Y,b+soft*tap.X)+Tap(a+soft*tap.Y,b-soft*tap.X))*.25f;
                    if (spread>0)
                    {
                        star.X=Tap(a+spread*tap.X,b+spread*tap.Y).X;
                        star.Z=Tap(a-spread*tap.X,b-spread*tap.Y).Z;
                    }
                    flare+=star*tap.Z;
                }
                if (v.Ghost > 0)
                {
                    Vector3 Ghost(float scale) => Tap((.5f-dx*scale)*smallWidth-.5f,(.5f-dy*scale)*smallHeight-.5f);
                    float edge = 1-Smooth(.32f,.39f,MathF.Max(MathF.Abs(dx),MathF.Abs(dy)));
                    flare += v.Ghost/100f * (Ghost(.68f)*new Vector3(.5f,.36f,.28f) + Ghost(1.3f)*new Vector3(.22f,.33f,.45f)*edge);
                }
                if (v.Ring > 0)
                {
                    float radius = MathF.Sqrt(dx*dx*aspect*aspect+dy*dy);
                    float step = .18f/MathF.Max(.001f,radius);
                    Vector3 Ring(float scale) => Tap(x-dx*step*smallWidth*scale,y-dy*step*smallHeight*scale);
                    flare += v.Ring/100f * new Vector3(Ring(.96f).X,Ring(1).Y,Ring(1.04f).Z)*Smooth(0,.16f,radius);
                }
                if (dirt != null) flare += bright[i] * (dirt[(int)(t*128)*128+(int)(u*128)]*v.Dirt/25500f);
                var light = Vector3.Min(Vector3.One,flare) + bright[i]*(v.Bloom/100f);
                if (v.Halo+v.Diffusion>0) light += wide[i]*((v.Halo+.55f*v.Diffusion)/100);
                if (v.Halation>0) light += Vector3.Max(Vector3.Zero,wide[i]-reduced[i])*new Vector3(1,.21f,.045f)*(v.Halation/100f);
                if (v.Glare > 0)
                {
                    Vector3 Pair(float n) => Tap(x-n*glareStep,y)+Tap(x+n*glareStep,y);
                    light += Vector3.Lerp(Vector3.One,new(.45f,.76f,1.55f),v.Anamorphic/100f)*v.Glare/100f * (.32f*Pair(1)+.13f*Pair(2)+.05f*Pair(4));
                }
                blur[i] = light * warmth;
            }
        });
    }

    private static Vector3 Hable(Vector3 x) =>
        (x*(.15f*x+new Vector3(.05f))+new Vector3(.004f))/(x*(.15f*x+new Vector3(.5f))+new Vector3(.06f)) - new Vector3(.06666667f);

    private static readonly Vector3 HableWhite = Hable(new(4.5f));

    private static Vector3 Tone(Vector3 c, FilterLook v, float midpoint)
    {
        // Keep overbright values through the operator and highlight desaturation, then apply gamma.
        if (v.Operator == 0)
        {
            if (v.Filmic == 0) return c;
            var high = Vector3.Max(Vector3.Zero,c-new Vector3(.65f));
            return c + v.Filmic/100f*(high/(Vector3.One+high/.35f)-high);
        }
        c = Vector3.Max(c,Vector3.Zero);
        if (v.Operator == 5)
        {
            c *= midpoint;
            var t = Vector3.Min(Vector3.One,c/.45f);
            c *= Vector3.One - v.Toe*.007f*(Vector3.One-t*t*(new Vector3(3)-2*t));
            float start = .95f-.0055f*v.Shoulder;
            var high = Vector3.Max(Vector3.Zero,c-new Vector3(start));
            return Vector3.Min(c,new Vector3(start))+high/(Vector3.One+high/(1-start));
        }
        var x = c*c;
        switch (v.Operator)
        {
            case 1:
                x *= 2;
                x = x*(Vector3.One+.25f*x)/(Vector3.One+x);
                break;
            case 2:
                x *= .82f;
                x = x*(2.51f*x+new Vector3(.03f))/(x*(2.43f*x+new Vector3(.59f))+new Vector3(.14f));
                break;
            case 3:
                var t = Vector3.Min(Vector3.One,Vector3.Log2(Vector3.One+5*x)/2.807355f);
                x = Vector3.Lerp(t*.75f,t*t*(new Vector3(3)-2*t),.52f);
                var level = Vector3.Dot(x,Luma);
                x = Vector3.Lerp(x,new Vector3(level),.22f*Smooth(.48f,1,level));
                break;
            case 4:
                x = Hable(3*x)/HableWhite;
                break;
        }
        return Vector3.SquareRoot(Vector3.Max(Vector3.Zero,x));
    }

    internal void Render(FilterLook v, string? lut = null, string? dirtMap = null)
    {
        v.Validate();
        float adjustment = v.Auto ? Meter(v) : 0;
        float ev = v.Bias/100f + adjustment;
        bool glow = v.Bloom + v.Glare + v.Halo + v.Star + v.Ghost + v.Ring + v.Dirt + v.Diffusion + v.Halation > 0;
        if (glow) { Bloom(v,ev); Lens(v,dirtMap); }
        var grade = v.NeedsGrade || lut != null ? new FilterGrade(v, lut) : null;
        float Adapt(int factor) => Math.Clamp(1+factor*adjustment/100,.5f,1.5f);
        float saturation = v.Saturation/100f*Adapt(v.AdaptSaturation);
        float contrast = v.Contrast/100f*Adapt(v.AdaptContrast);
        float gamma = 100f/v.Gamma/Adapt(v.AdaptGamma);
        float midpoint = MathF.Pow(2,(v.Midpoint/100f-.5f)*1.5f);
        var gain = MathF.Pow(2, ev/2.2f) *
                   Vector3.Lerp(Vector3.One, new Vector3(v.Red, v.Green, v.Blue)/255, v.Tint/100f);
        static int Channel(float c) => (int)(255 * Math.Clamp(c,0,1) + .5f);
        Parallel.For(0,height,Workers,y =>
        {
            for (int x = 0; x < width; ++x)
            {
                var i = y*width+x;
                var c = source[i];
                float rx = (x+.5f)/width-.5f, ry = (y+.5f)/height-.5f;
                float radius = rx*rx+ry*ry, warp=radius*v.Distortion*.0014f;
                if (v.Distortion!=0 || v.Aberration!=0)
                {
                    Vector3 Tap(float d) => Sample(source,width,height,x+rx*width*d,y+ry*height*d);
                    c = Tap(warp);
                    float shift=radius*v.Aberration*.00015f;
                    if (shift>0) { c.X=Tap(warp+shift).X; c.Z=Tap(warp-shift).Z; }
                }
                if (v.Sharpness > 0)
                {
                    var n = (source[x > 0 ? i-1 : i] + source[x+1 < width ? i+1 : i] +
                             source[y > 0 ? i-width : i] + source[y+1 < height ? i+width : i]) / 4;
                    c += Vector3.Clamp((c-n)*(v.Sharpness/100f), new(-.12f), new(.12f));
                }
                if (glow)
                {
                    float u = (x+.5f)*smallWidth/width-.5f, t = (y+.5f)*smallHeight/height-.5f;
                    c += Sample(blur,smallWidth,smallHeight,u,t) * (Vector3.One - Vector3.Clamp(c,Vector3.Zero,Vector3.One));
                }
                var warmth = v.Temperature / 400f * (2 * Math.Clamp(Vector3.Dot(c, Luma), 0, 1) - .7f);
                c *= gain * new Vector3(1 + warmth, 1, 1 - warmth);
                c = Vector3.Lerp(new Vector3(Vector3.Dot(c,Luma)),c,saturation);
                c = (c - new Vector3(.5f))*contrast + new Vector3(.5f + v.Brightness/500f);
                c = Tone((c-new Vector3(v.Black/100f))*(100f/(v.White-v.Black)),v,midpoint);
                if (v.FilmicContrast > 0)
                {
                    var t=Vector3.Clamp(c,Vector3.Zero,Vector3.One);
                    c=Vector3.Lerp(c,t*t*(new Vector3(3)-2*t),v.FilmicContrast*.0045f);
                }
                if (v.Bleach > 0)
                {
                    var level = Vector3.Dot(c,Luma);
                    c = Vector3.Lerp(c,new Vector3(level),v.Bleach/100f*Smooth(.62f,1,level));
                }
                c = Vector3.Clamp(c,Vector3.Zero,Vector3.One);
                if (gamma != 1) c = new(MathF.Pow(c.X,gamma),MathF.Pow(c.Y,gamma),MathF.Pow(c.Z,gamma));
                if (grade != null) c = grade.Map(c);
                if (v.Vignette > 0)
                {
                    float u = (x+.5f)*2/width-1, t = (y+.5f)*2/height-1;
                    c *= 1 - v.Vignette/100f * Smooth(.18f,1.8f,u*u+t*t);
                }
                if (v.Grain>0)
                {
                    float noise=52.9829189f*((x*.06711056f+y*.00583715f)%1);
                    c+=new Vector3((noise%1-.5f)*v.Grain*.0009f);
                }
                pixels[i] = Channel(c.X) << 16 | Channel(c.Y) << 8 | Channel(c.Z);
            }
        });
        var data = Processed.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try { Marshal.Copy(pixels, 0, data.Scan0, pixels.Length); }
        finally { Processed.UnlockBits(data); }
    }

    public void Dispose() { Original.Dispose(); Processed.Dispose(); }
}

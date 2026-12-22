using System.Globalization;

namespace BiliVision.Core.Playback;

public readonly record struct SampleTime(long Ticks, long Duration)
{
    public double Seconds => Ticks / 1e7;
    public double Period => Duration / 1e7;
    public bool Matches(double seconds) => double.IsFinite(seconds) && Math.Abs(seconds - Seconds) < Period * 0.45;
}

// Collate submitted media timestamps (100 ns), never derive a frame number by rounding a wall clock.
public sealed class FrameTimeline
{
    private readonly object _sync = new();
    private readonly Queue<SampleTime> _samples = new();
    public void Add(long pts, long duration, bool discontinuity)
    {
        lock (_sync)
        {
            if (discontinuity) _samples.Clear();
            if (duration <= 0) return;
            _samples.Enqueue(new(pts, duration));
            while (_samples.Count > 4096) _samples.Dequeue();
        }
    }
    public (SampleTime Time, bool Presented) Resolve(long position, long submitted)
    {
        lock (_sync)
        {
            // Treat a late or differently scaled ETW timestamp as unverified.
            var t = _samples.DefaultIfEmpty().MinBy(s => Math.Abs(s.Ticks - (double)submitted));
            if (submitted >= 0 && t.Duration > 0 && Math.Abs(t.Ticks - submitted) <= 1000 &&
                Math.Abs(t.Ticks - position) <= t.Duration + 1000) return (t, true);
            var clock = _samples.Where(s => s.Ticks <= position + 1000).DefaultIfEmpty().MaxBy(s => s.Ticks);
            if (clock.Duration == 0 || Math.Abs(clock.Ticks - position) > clock.Duration * 1.5)
                throw new InvalidOperationException("未找到暂停点的视频样本，请继续播放两秒后重试");
            return (clock, false);
        }
    }
}

public sealed class HdrReading
{
    public int Width { get; }
    public int Height { get; }
    public int[] Counts { get; } = new int[11];
    public static readonly double[] Bounds = [0,0.1,1,5,10,25,50,100,203,400,1000];
    public double Mean { get; }
    public double Peak { get; }
    public double ActiveMean { get; }
    public double ActiveMedian { get; }
    public int Pixels => Width*Height;
    private readonly int[] _histogram = new int[65537];
    private readonly double[] _structure = new double[96*54];
    // Keep a sparse set in memory for matched-position luminance bands, never persist pixels.
    private readonly float[] _points;
    private static float HalfValue(ushort x) => (float)BitConverter.UInt16BitsToHalf(x);

    public HdrReading(int width, int height, ReadOnlySpan<ushort> rgba)
    {
        if (width < 96 || height < 54 || (long)width*height > 36000000 || rgba.Length != width*height*4)
            throw new InvalidDataException("无效的 FP16 图像尺寸");
        Width=width; Height=height;
        _points = new float[((width+3)/4)*((height+3)/4)];
        int count=0, transparent=0, active=0;
        double sum=0, max=0, nonBlack=0;
        for (int y=0; y<height; y++)
        {
            int row=y*54/height*96;
            for (int x=0; x<width; x++)
            {
                int i=(width*y+x)*4;
                double l=80*(0.2126*HalfValue(rgba[i])+0.7152*HalfValue(rgba[i+1])+0.0722*HalfValue(rgba[i+2]));
                if (!double.IsFinite(l)) throw new InvalidDataException("FP16 非有限像素");
                if (!(HalfValue(rgba[i+3])>=0.98f)) transparent++;
                // Negative wide-gamut components must participate before the luminance clamp.
                l=Math.Max(0,l);
                sum+=l;
                max=Math.Max(max,l);
                if (l>=0.1) { active++; nonBlack+=l; }
                int b=0;
                while (b+1<Bounds.Length && l>=Bounds[b+1]) b++;
                Counts[b]++;
                _histogram[Math.Min(65536,(int)Math.Round(512*Math.Sqrt(l)))]++;
                _structure[row+x*96/width]+=Math.Log(1+l);
                if (((x|y)&3)==0) _points[count++]=(float)l;
            }
        }
        if (transparent>Pixels*0.02) throw new InvalidDataException("透明像素过多，可能未采到视频层");
        if (active<Pixels*0.01 || max<0.5) throw new InvalidDataException("近黑帧或视频层不可见，请选有细节的画面");
        if (max>16384) throw new InvalidDataException("异常 FP16 峰值，请重试");
        Mean=sum/Pixels; Peak=max; ActiveMean=nonBlack/active;
        ActiveMedian=Percentile(1-0.5*active/Pixels);
        for(int y=0;y<54;y++)
            for(int x=0;x<96;x++)
                _structure[y*96+x]/=((width*(x+1)+95)/96-(width*x+95)/96)*((height*(y+1)+53)/54-(height*y+53)/54);
    }

    public double Percentile(double fraction)
    {
        int rank=Math.Max(1,(int)Math.Ceiling(fraction*Pixels));
        for(int i=0;i<_histogram.Length;i++)
            if ((rank-=_histogram[i])<=0) return Math.Min(Peak,(i/512d)*(i/512d));
        return Peak;
    }
    public double[] Levels => [Mean,Percentile(.1),Percentile(.5),Percentile(.9),Percentile(.95),Percentile(.99),Peak,ActiveMean,ActiveMedian];
    public static readonly string[] Names = ["平均","P10 暗部","P50 中位","P90","P95","P99","最大值","非黑平均","非黑中位"];
    public string Summary => FormattableString.Invariant($"{Width}x{Height} ")+
        string.Join(" ",Levels.Select((x,i)=>Names[i]+"="+x.ToString("F3",CultureInfo.InvariantCulture)))+
        " cd/m² count="+string.Join(",",Counts);

    public (double Image, double Edges) Similarity(HdrReading other)
    {
        if (Width!=other.Width || Height!=other.Height) throw new InvalidOperationException("窗口分辨率改变，请重新采样");
        double Correlation(bool edges)
        {
            double sx=0,sy=0,xx=0,yy=0,xy=0,n=0;
            for(int i=0;i<_structure.Length;i++)
            {
                void Add(int j)
                {
                    double a=_structure[i]-(j<0?0:_structure[j]);
                    double b=other._structure[i]-(j<0?0:other._structure[j]);
                    sx+=a; sy+=b; xx+=a*a; yy+=b*b; xy+=a*b; n++;
                }
                if (!edges) Add(-1);
                else { if(i%96!=0) Add(i-1); if(i>=96) Add(i-96); }
            }
            double vx=xx-sx*sx/n, vy=yy-sy*sy/n;
            if (vx/n<1e-5 || vy/n<1e-5) return 0;
            return (xy-sx*sy/n)/Math.Sqrt(vx*vy);
        }
        return (Correlation(false),Correlation(true));
    }

    public IEnumerable<(double Low,double High,int N,double Reference,double Other)> Bands(HdrReading other)
    {
        if (Width!=other.Width || Height!=other.Height) yield break;
        double[] limits=[0.1,1,10,50,100,203,400,1000,16385];
        for(int b=1;b<limits.Length;b++)
        {
            double a=0,c=0;int n=0;
            for(int i=0;i<_points.Length;i++)
                if (_points[i]>=limits[b-1] && _points[i]<limits[b])
                { a+=_points[i]; c+=other._points[i]; n++; }
            if(n>=32) yield return (limits[b-1],limits[b],n,a/n,c/n);
        }
    }
}

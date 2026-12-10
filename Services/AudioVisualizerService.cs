using NAudio.Wave;

namespace HadIsland.Services;

public sealed class AudioVisualizerService : IDisposable
{
    private const int FftSize = 256;
    private WasapiLoopbackCapture? _capture;
    private readonly double[] _ringBuffer = new double[FftSize];
    private int _ringPos;
    private readonly double[] _re = new double[FftSize];
    private readonly double[] _im = new double[FftSize];
    private readonly double[] _bands = new double[5];
    private readonly object _lock = new();
    private bool _running;

    public double[] GetBandsSnapshot()
    {
        lock (_lock) return (double[])_bands.Clone();
    }

    public void Start()
    {
        if (_running) return;
        try
        {
            _capture = new WasapiLoopbackCapture();
            _capture.DataAvailable += OnDataAvailable;
            _capture.RecordingStopped += (_, _) => _running = false;
            _capture.StartRecording();
            _running = true;
        }
        catch { Stop(); }
    }

    public void Stop()
    {
        _running = false;
        if (_capture is not null)
        {
            try
            {
                _capture.DataAvailable -= OnDataAvailable;
                _capture.StopRecording();
                _capture.Dispose();
            }
            catch { }
            _capture = null;
        }
        lock (_lock) Array.Clear(_bands);
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (_capture is null || e.BytesRecorded <= 0) return;

        var fmt = _capture.WaveFormat;
        int channels = Math.Max(1, fmt.Channels);
        bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat && fmt.BitsPerSample == 32;
        int frameBytes = (fmt.BitsPerSample / 8) * channels;
        if (frameBytes <= 0) return;

        int frames = e.BytesRecorded / frameBytes;
        for (int i = 0; i < frames; i++)
        {
            int offset = i * frameBytes;
            double sample = isFloat
                ? BitConverter.ToSingle(e.Buffer, offset)
                : (fmt.BitsPerSample == 16 ? BitConverter.ToInt16(e.Buffer, offset) / 32768.0 : 0);

            _ringBuffer[_ringPos] = sample;
            _ringPos = (_ringPos + 1) % FftSize;
        }

        ComputeBands();
    }

    private void ComputeBands()
    {
        for (int i = 0; i < FftSize; i++)
        {
            double window = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
            _re[i] = _ringBuffer[(_ringPos + i) % FftSize] * window;
            _im[i] = 0.0;
        }

        RunFft(_re, _im);

        int[] starts = [1, 3, 7, 15, 32];
        int[] ends   = [3, 7, 15, 32, 68];

        lock (_lock)
        {
            for (int b = 0; b < 5; b++)
            {
                double sum = 0;
                int count = 0;
                for (int k = starts[b]; k < ends[b] && k < FftSize / 2; k++)
                {
                    sum += Math.Sqrt(_re[k] * _re[k] + _im[k] * _im[k]);
                    count++;
                }

                double avg = count > 0 ? sum / count : 0;
                double normalized = Math.Clamp(Math.Log10(1.0 + avg * 6.5) * 1.15, 0.08, 1.0);
                double factor = normalized > _bands[b] ? 0.55 : 0.22;
                _bands[b] += (normalized - _bands[b]) * factor;
            }
        }
    }

    private static void RunFft(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double angle = -2.0 * Math.PI / len;
            double wLenRe = Math.Cos(angle);
            double wLenIm = Math.Sin(angle);

            for (int i = 0; i < n; i += len)
            {
                double wRe = 1.0, wIm = 0.0;
                int half = len >> 1;
                for (int j = 0; j < half; j++)
                {
                    int uIdx = i + j;
                    int vIdx = uIdx + half;
                    double vRe = re[vIdx] * wRe - im[vIdx] * wIm;
                    double vIm = re[vIdx] * wIm + im[vIdx] * wRe;

                    re[vIdx] = re[uIdx] - vRe;
                    im[vIdx] = im[uIdx] - vIm;
                    re[uIdx] += vRe;
                    im[uIdx] += vIm;

                    double nextRe = wRe * wLenRe - wIm * wLenIm;
                    wIm = wRe * wLenIm + wIm * wLenRe;
                    wRe = nextRe;
                }
            }
        }
    }

    public void Dispose() => Stop();
}

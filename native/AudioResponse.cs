namespace TaskbarLyrics;

// The capture thread owns the filter and peak for the lifetime of the widget.
// Only the pending RMS batch belongs to a particular WASAPI stream.
internal sealed class BassLevel
{
    float lowPass, alpha, peak = .02f;
    double sum;
    int frames;
    volatile float level;
    long lastDataTicks;

    internal float Read(long nowTicks) =>
        nowTicks - Volatile.Read(ref lastDataTicks) > TimeSpan.TicksPerMillisecond * 250 ? 0 : level;

    internal int BeginStream(int sampleRate, int bufferFrames)
    {
        alpha = 1f - MathF.Exp(-2f * MathF.PI * 150f / sampleRate);
        sum = 0;
        frames = 0;
        // WasapiLoopbackCapture in 0.4 waited half the endpoint buffer before
        // draining all available packets into a single DataAvailable event.
        return Math.Max(1, (int)(1000L * bufferFrames / sampleRate / 2));
    }

    internal unsafe void Append(byte* data, int count, int channels, int stride, int bits, bool ieeeFloat)
    {
        for (int i = 0; i < count; i++)
        {
            float mono = 0;
            if (data != null)
            {
                for (int c = 0; c < channels; c++)
                {
                    var p = data + c * (bits / 8);
                    mono += ieeeFloat ? *(float*)p : bits switch
                    {
                        16 => *(short*)p / 32768f,
                        24 => ((p[0] << 8) | (p[1] << 16) | (p[2] << 24)) / 2147483648f,
                        _ => *(int*)p / 2147483648f
                    };
                }
                data += stride;
            }
            lowPass += alpha * (mono / channels - lowPass);
            sum += lowPass * lowPass;
        }
        frames += count;
    }

    internal int PendingFrames => frames;

    internal void Publish(long nowTicks)
    {
        if (frames == 0) return; // No packets: let the previous measurement expire.
        float rms = (float)Math.Sqrt(sum / frames);
        peak = Math.Max(peak * .997f, rms);
        level = Math.Clamp(rms / Math.Max(peak, .02f), 0f, 1f);
        Volatile.Write(ref lastDataTicks, nowTicks);
        sum = 0;
        frames = 0;
    }
}

// Match OverlayWindow.AnimateRing, including its silence-only cutoff. The
// position interpolator's snap-to-target threshold would erase small beats.
internal sealed class MusicPulse
{
    double note, fast, slow;

    internal (double Level, double Attack, double Glow) Advance(double level, bool visualizer)
    {
        note += (level - note) * .12;
        fast += (level - fast) * (level > fast ? .5 : .1);
        slow += (level - slow) * .03;
        if (level == 0 && note < .0001 && fast < .0001) note = fast = 0;
        double attack = Math.Clamp((fast - slow) * 2.5, 0, 1);
        double glow = visualizer ? Math.Clamp(.15 + .55 * fast + .6 * attack, 0, 1) : .6;
        return (note, attack, glow);
    }
}

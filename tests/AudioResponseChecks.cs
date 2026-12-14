namespace TaskbarLyrics;

internal static class AudioResponseChecks
{
    static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
    }

    internal static unsafe void Run()
    {
        var bass = new BassLevel();
        var split = new BassLevel();
        long now = DateTime.UtcNow.Ticks;
        const long ms = TimeSpan.TicksPerMillisecond;
        Check(bass.BeginStream(48000, 4800) == 50 && split.BeginStream(44100, 2646) == 30,
            "Poll at half the actual endpoint buffer duration");
        split.BeginStream(48000, 4800);
        float[] samples = new float[2400];
        fixed (float* data = samples)
        {
            for (int batch = 0; batch <= 60; batch++)
            {
                if (batch == 60)
                {
                    float soft = bass.Read(now);
                    Check(Math.Abs(soft - .1 / Math.Pow(.997, 40)) < .0001, "Peak decay per RMS batch");
                    bass.Publish(now + 200 * ms);
                    Check(bass.Read(now + 250 * ms) == soft && bass.Read(now + 250 * ms + 1) == 0,
                        "Empty polls must not extend the 250 ms timeout");
                    now += 3000 * ms;
                    split.BeginStream(48000, 4800);
                }
                for (int i = 0; i < samples.Length; i++)
                {
                    double amplitude = batch < 20 ? .5 : batch == 40 && i < 480 ? .35 : .05;
                    samples[i] = (float)(amplitude * Math.Sin(2 * Math.PI * 100 * i / 48000));
                }
                now += 50 * ms;
                bass.Append((byte*)data, samples.Length, 1, 4, 32, true);
                for (int i = 0; i < samples.Length; i += 480)
                    split.Append((byte*)(data + i), 480, 1, 4, 32, true);
                bass.Publish(now);
                split.Publish(now);
                Check(split.Read(now) == bass.Read(now), "Packet boundaries or pause changed the bass response");
            }
            Array.Clear(samples);
            split.Append(null, samples.Length, 1, 4, 32, true);
            bass.Append((byte*)data, samples.Length, 1, 4, 32, true);
            split.Publish(now);
            bass.Publish(now);
            Check(split.Read(now) == bass.Read(now), "WASAPI silence equals zero PCM");
        }
        var pulse = new MusicPulse();
        var first = pulse.Advance(.0005, true);
        Check(first.Level == .0005 * .12 && first.Attack > 0, "Quiet input must not snap");
        for (int i = 0; i < 200; i++) pulse.Advance(0, true);
        Check(pulse.Advance(0, true) == (0d, 0d, .15), "Idle baseline");
        Check(pulse.Advance(0, false).Glow == .6, "Disabled visualizer");
        Console.WriteLine("OK original audio batching, peak decay, pause, silence and beat envelope");
    }
}

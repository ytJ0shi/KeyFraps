using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace KeyFraps
{
    // Admin-Protokollierer: lock-freie Warteschlange, ein Hintergrund-Thread schreibt gepuffert auf die Platte.
    // Wird nur von AdminMode benutzt; alle Aufrufe sind billig und werfen nie.
    internal sealed class AdminLogger
    {
        private const long MaxBytes = 200L * 1024 * 1024; // Sicherheitsgrenze pro Sitzung

        private readonly struct Entry
        {
            public readonly long Ticks;
            public readonly int Thread;
            public readonly string Category, Message;
            public Entry(long t, int th, string c, string m) { Ticks = t; Thread = th; Category = c; Message = m; }
        }

        // Pro Quelle aggregierte Frame-Zeiten (eine Zeile pro Sekunde statt pro Frame).
        private sealed class FrameAgg
        {
            public readonly object Gate = new();
            public int Count;
            public double Sum, Min = double.MaxValue, Max;
            public int Slow; // Frames > 33 ms
        }

        private readonly ConcurrentQueue<Entry> _queue = new();
        private readonly ConcurrentDictionary<string, FrameAgg> _frames = new();
        private readonly ConcurrentDictionary<string, long> _counts = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly ManualResetEventSlim _wake = new(false);
        private readonly Thread _thread;
        private readonly object _cfgGate = new();
        private StreamWriter _events;
        private long _bytes;
        private long _dropped;
        private int _configWritten;
        private volatile bool _stop;
        private long _lastFrameFlush;

        public string Directory { get; }
        public long Dropped => Interlocked.Read(ref _dropped);
        public long Bytes => Interlocked.Read(ref _bytes);

        public AdminLogger(string directory)
        {
            Directory = directory;
            System.IO.Directory.CreateDirectory(directory);
            _events = new StreamWriter(new FileStream(Path.Combine(directory, "events.log"), FileMode.Create, FileAccess.Write, FileShare.Read), new UTF8Encoding(false), 32768);
            _events.WriteLine("# KeyFraps Admin-Log, Zeit in ms seit Start | Thread | Kategorie | Meldung");
            _thread = new Thread(Run) { IsBackground = true, Name = "KeyFraps.AdminLogger", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        public void Log(string category, string message)
        {
            if (_stop) return;
            if (Interlocked.Read(ref _bytes) > MaxBytes) { Interlocked.Increment(ref _dropped); return; }
            category ??= "misc";
            _counts.AddOrUpdate(category, 1, (_, c) => c + 1);
            _queue.Enqueue(new Entry(_clock.ElapsedTicks, Environment.CurrentManagedThreadId, category, message ?? ""));
        }

        public void Frame(string source, double frameMs)
        {
            if (_stop || string.IsNullOrEmpty(source)) return;
            FrameAgg a = _frames.GetOrAdd(source, _ => new FrameAgg());
            lock (a.Gate)
            {
                a.Count++;
                a.Sum += frameMs;
                if (frameMs < a.Min) a.Min = frameMs;
                if (frameMs > a.Max) a.Max = frameMs;
                if (frameMs > 33.4) a.Slow++;
            }
        }

        // Erster Aufruf -> config.json, spaetere Aenderungen -> config-changes.jsonl (je eine JSON-Zeile mit Grund und Zeit).
        public void Config(object snapshot, string reason)
        {
            if (_stop || snapshot == null) return;
            try
            {
                string json = JsonSerializer.Serialize(snapshot, snapshot.GetType(), new JsonSerializerOptions { WriteIndented = true });
                lock (_cfgGate)
                {
                    if (Interlocked.Exchange(ref _configWritten, 1) == 0)
                    {
                        File.WriteAllText(Path.Combine(Directory, "config.json"), json, new UTF8Encoding(false));
                    }
                    else
                    {
                        string one = JsonSerializer.Serialize(snapshot, snapshot.GetType());
                        string line = "{\"ms\":" + Ms(_clock.ElapsedTicks) + ",\"reason\":" + JsonSerializer.Serialize(reason ?? "") + ",\"config\":" + one + "}";
                        File.AppendAllText(Path.Combine(Directory, "config-changes.jsonl"), line + Environment.NewLine, new UTF8Encoding(false));
                    }
                }
                Log("config", reason ?? "snapshot");
            }
            catch
            {
            }
        }

        public IReadOnlyDictionary<string, long> Counts => _counts;
        public double ElapsedMs => _clock.ElapsedTicks * 1000.0 / Stopwatch.Frequency;

        // Beendet den Schreib-Thread und leert alle Puffer.
        public void Stop()
        {
            _stop = true;
            _wake.Set();
            try { _thread.Join(3000); } catch { }
            try { _events?.Dispose(); } catch { }
            _events = null;
        }

        private static string Ms(long ticks) => (ticks * 1000.0 / Stopwatch.Frequency).ToString("F1", CultureInfo.InvariantCulture);

        private void Run()
        {
            long lastFlush = Stopwatch.GetTimestamp();
            while (true)
            {
                bool stopping = _stop;
                try
                {
                    Drain();
                    FlushFrames(stopping);
                    long now = Stopwatch.GetTimestamp();
                    if (stopping || now - lastFlush > Stopwatch.Frequency / 2)
                    {
                        _events.Flush();
                        lastFlush = now;
                    }
                }
                catch
                {
                    // Plattenfehler duerfen die App nie beeintraechtigen.
                }
                if (stopping) return;
                _wake.Wait(200);
                _wake.Reset();
            }
        }

        private void Drain()
        {
            var sb = new StringBuilder(256);
            while (_queue.TryDequeue(out Entry e))
            {
                sb.Clear();
                sb.Append(Ms(e.Ticks).PadLeft(10)).Append(" | T").Append(e.Thread).Append(" | ").Append(e.Category).Append(" | ")
                  .Append(e.Message.Replace('\r', ' ').Replace('\n', ' '));
                string line = sb.ToString();
                _events.WriteLine(line);
                Interlocked.Add(ref _bytes, line.Length + 2);
            }
        }

        // Je Sekunde (und beim Beenden) eine Zeile pro Quelle: fps (Durchschnitt), min/max Frame-ms, Anzahl langsamer Frames.
        private void FlushFrames(bool force)
        {
            long now = _clock.ElapsedTicks;
            if (!force && now - _lastFrameFlush < Stopwatch.Frequency) return;
            _lastFrameFlush = now;
            foreach (var kv in _frames)
            {
                FrameAgg a = kv.Value;
                int n, slow;
                double sum, min, max;
                lock (a.Gate)
                {
                    n = a.Count; sum = a.Sum; min = a.Min; max = a.Max; slow = a.Slow;
                    a.Count = 0; a.Sum = 0; a.Min = double.MaxValue; a.Max = 0; a.Slow = 0;
                }
                if (n == 0) continue;
                string line = string.Format(CultureInfo.InvariantCulture,
                    "{0,10} | T- | frame | {1}: frames={2} avgMs={3:F2} minMs={4:F2} maxMs={5:F2} fpsAvg={6:F1} slow(>33ms)={7}",
                    Ms(now), kv.Key, n, sum / n, min, max, sum > 0 ? 1000.0 * n / sum : 0, slow);
                _events.WriteLine(line);
                Interlocked.Add(ref _bytes, line.Length + 2);
            }
        }
    }
}

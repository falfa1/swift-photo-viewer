using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace SwiftPhoto
{
    internal sealed class Job
    {
        public readonly string Key;
        public readonly DecodeRequest Request;
        public readonly bool Urgent;        // belongs to the photo on screen
        internal long StartedAt;

        public Job(JobKind kind, string path, int maxW, int maxH, bool urgent)
        {
            Request = new DecodeRequest();
            Request.Kind = kind; Request.Path = path; Request.MaxW = maxW; Request.MaxH = maxH;
            Urgent = urgent;
            Key = MakeKey(kind, path);
        }

        public JobKind Kind { get { return Request.Kind; } }
        public string Path { get { return Request.Path; } }
        public static string MakeKey(JobKind kind, string path) { return (int)kind + "|" + path; }
    }

    internal sealed class JobResult
    {
        public Job Job;
        public DecodeReply Reply;
        public PixelImage Image;            // null on error or for Info jobs
    }

    /// <summary>
    /// Runs decode jobs on a few helper processes. The window calls SetWanted with everything it
    /// currently needs, most important first. Anything no longer wanted is dropped, and a helper
    /// stuck on an unwanted or hopeless file is ended and replaced.
    /// </summary>
    internal sealed class DecodeService : IDisposable
    {
        const int StaleGraceMs = 250;
        public static int TimeoutMs = 60000;

        readonly object gate = new object();
        readonly List<Job> queue = new List<Job>();
        readonly Lane[] lanes;
        readonly IntPtr processJob;
        readonly string exePath;
        readonly ConcurrentQueue<JobResult> results = new ConcurrentQueue<JobResult>();
        readonly HashSet<string> uncollected = new HashSet<string>();   // finished, but the window has not picked it up yet
        volatile bool stopping;

        /// <summary>Raised on a background thread whenever a result is ready to collect.</summary>
        public Action ResultReady;

        public DecodeService(string workerExe)
        {
            exePath = workerExe;
            processJob = Native.CreateKillOnCloseJob();
            // Lane 0 only takes urgent work, so the photo on screen never waits behind preloading.
            int count = 1 + Math.Max(1, Math.Min(IntPtr.Size == 4 ? 1 : 3, Environment.ProcessorCount / 2 - 1));
            lanes = new Lane[count];
            for (int i = 0; i < count; i++) lanes[i] = new Lane(this, i);
        }

        public int WorkerRestarts;

        public bool TryGetResult(out JobResult r)
        {
            if (!results.TryDequeue(out r)) return false;
            lock (gate) uncollected.Remove(r.Job.Key);
            return true;
        }

        public void SetWanted(List<Job> wanted)
        {
            long now = Clock.Ms;
            lock (gate)
            {
                if (stopping) return;
                HashSet<string> keys = new HashSet<string>();
                queue.Clear();
                foreach (Job j in wanted)
                {
                    if (!keys.Add(j.Key)) continue;
                    bool running = uncollected.Contains(j.Key);
                    foreach (Lane l in lanes) if (l.Current != null && l.Current.Key == j.Key) { running = true; break; }
                    if (!running) queue.Add(j);
                }
                bool urgentWaiting = queue.Count > 0 && queue[0].Urgent;
                foreach (Lane l in lanes)
                {
                    Job c = l.Current;
                    if (urgentWaiting && c != null && !keys.Contains(c.Key) && now - c.StartedAt > StaleGraceMs) l.Kill(Wic.E_CANCELLED);
                }
                Monitor.PulseAll(gate);
            }
        }

        Job Take(int lane)
        {
            for (int i = 0; i < queue.Count; i++)
            {
                if (lane == 0 && !queue[i].Urgent) continue;
                Job j = queue[i];
                queue.RemoveAt(i);
                return j;
            }
            return null;
        }

        void Publish(JobResult r)
        {
            results.Enqueue(r);
            Action a = ResultReady;
            if (a != null) a();
        }

        public void Dispose()
        {
            lock (gate)
            {
                stopping = true;
                queue.Clear();
                foreach (Lane l in lanes) l.Kill(Wic.E_CANCELLED);
                Monitor.PulseAll(gate);
            }
            JobResult r;
            while (results.TryDequeue(out r)) if (r.Image != null) r.Image.Dispose();
        }

        /// <summary>Test hook: how many helper processes are running.</summary>
        internal int LiveWorkers { get { int n = 0; lock (gate) foreach (Lane l in lanes) if (l.Alive) n++; return n; } }

        /// <summary>Test hook: ends every helper process as if it had crashed.</summary>
        internal void CrashAllWorkers()
        {
            lock (gate) foreach (Lane l in lanes) l.Kill(0);
        }

        // ---------------------------------------------------------------------------------

        sealed class Lane
        {
            readonly DecodeService owner;
            readonly int index;
            public Job Current;             // guarded by owner.gate
            Process process;                // guarded by owner.gate
            int killReason;
            BinaryReader input;
            BinaryWriter output;
            Decoder local;                  // used only if helper processes cannot be started
            int startFailures;

            public Lane(DecodeService o, int i)
            {
                owner = o; index = i;
                Thread t = new Thread(Run);
                t.IsBackground = true;
                t.Name = "Decode lane " + i;
                t.Start();
            }

            void Run()
            {
                // Lanes 0 and 1 warm up at once so the first photo does not wait for a process to start.
                if (index <= 1) EnsureWorker();
                while (true)
                {
                    Job job;
                    lock (owner.gate)
                    {
                        while ((job = owner.Take(index)) == null && !owner.stopping) Monitor.Wait(owner.gate);
                        if (owner.stopping) return;
                        Current = job;
                        killReason = 0;
                        job.StartedAt = Clock.Ms;
                    }

                    JobResult r = new JobResult();
                    r.Job = job;
                    try { Execute(job, r); }
                    catch (Exception e)
                    {
                        Log.Write("Decode lane: " + e);
                        r.Reply = DecodeReply.Fail(Wic.E_BAD_IMAGE);
                        r.Image = null;
                    }
                    lock (owner.gate)
                    {
                        Current = null;
                        owner.uncollected.Add(job.Key);
                        if (owner.stopping) { if (r.Image != null) r.Image.Dispose(); return; }
                    }
                    owner.Publish(r);
                }
            }

            void Execute(Job job, JobResult r)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    if (owner.stopping) { r.Reply = DecodeReply.Fail(Wic.E_CANCELLED); return; }
                    if (!EnsureWorker())
                    {
                        if (local == null) local = new Decoder();
                        r.Reply = local.Handle(job.Request);
                        Open(r);
                        local.ReleaseHeld();
                        return;
                    }

                    Timer watchdog = new Timer(delegate { lock (owner.gate) if (Current == job) Kill(Wic.E_TIMEOUT); }, null, TimeoutMs, Timeout.Infinite);
                    try
                    {
                        job.Request.Write(output);
                        r.Reply = DecodeReply.Read(input);
                        Open(r);
                        if (r.Image != null)
                        {
                            DecodeRequest done = new DecodeRequest();
                            done.Kind = JobKind.Release; done.Path = "";
                            try { done.Write(output); } catch (IOException) { }   // next job notices and restarts it
                        }
                        return;
                    }
                    catch (Exception e)
                    {
                        // The helper crashed, was ended, or sent nonsense. Replace it.
                        int reason;
                        lock (owner.gate) { reason = killReason; killReason = 0; }
                        Interlocked.Increment(ref owner.WorkerRestarts);
                        DropWorker();
                        r.Image = null;
                        if (reason != 0) { r.Reply = DecodeReply.Fail(reason); return; }
                        Log.Write("Decoder process lost (" + e.GetType().Name + ") on " + job.Path);
                        r.Reply = DecodeReply.Fail(Wic.E_DECODER_DIED);   // kept if the retry also fails
                    }
                    finally { watchdog.Dispose(); }
                }
            }

            static void Open(JobResult r)
            {
                if (r.Reply.Error == 0 && r.Reply.MapBytes > 0)
                {
                    try { r.Image = new PixelImage(r.Reply); }
                    catch (OutOfMemoryException) { r.Reply = DecodeReply.Fail(Wic.E_OUTOFMEMORY); }
                    catch (IOException)
                    {
                        // Not enough address space or commit to map the pixels.
                        r.Reply = DecodeReply.Fail(Wic.E_OUTOFMEMORY);
                    }
                }
            }

            bool EnsureWorker()
            {
                if (process != null)
                {
                    bool dead;
                    try { dead = process.HasExited; } catch (Exception) { dead = true; }
                    if (!dead) return true;
                    DropWorker();
                }
                if (owner.exePath == null || startFailures >= 3) return false;
                try
                {
                    ProcessStartInfo si = new ProcessStartInfo(owner.exePath, "--decode-worker");
                    si.UseShellExecute = false;
                    si.CreateNoWindow = true;
                    si.RedirectStandardInput = true;
                    si.RedirectStandardOutput = true;
                    si.WorkingDirectory = Environment.SystemDirectory;   // do not pin the photo's folder
                    Process p = Process.Start(si);
                    if (owner.processJob != IntPtr.Zero) Native.AssignProcessToJobObject(owner.processJob, p.Handle);
                    lock (owner.gate)
                    {
                        process = p;
                        if (owner.stopping) { Kill(Wic.E_CANCELLED); return true; }
                    }
                    input = new BinaryReader(p.StandardOutput.BaseStream);
                    output = new BinaryWriter(new BufferedStream(p.StandardInput.BaseStream, 4096));
                    if (input.ReadInt32() != Decoder.ProtocolVersion) throw new InvalidDataException("Decoder version mismatch");
                    startFailures = 0;
                    return true;
                }
                catch (Exception e)
                {
                    startFailures++;
                    Log.Write("Could not start decoder process: " + e.Message);
                    DropWorker();
                    return false;
                }
            }

            /// <summary>Call with owner.gate held.</summary>
            public void Kill(int reason)
            {
                killReason = reason;
                try { if (process != null && !process.HasExited) process.Kill(); }
                catch (Exception) { }
            }

            /// <summary>Call with owner.gate held.</summary>
            public bool Alive { get { try { return process != null && !process.HasExited; } catch (Exception) { return false; } } }

            void DropWorker()
            {
                lock (owner.gate)
                {
                    if (process == null) return;
                    try { if (!process.HasExited) process.Kill(); } catch (Exception) { }
                    try { process.Dispose(); } catch (Exception) { }
                    process = null;
                    if (input != null) { try { input.Dispose(); } catch (Exception) { } input = null; }
                    if (output != null) { try { output.Dispose(); } catch (Exception) { } output = null; }
                }
            }
        }
    }
}

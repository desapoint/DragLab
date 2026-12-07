using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DragLab.Domain
{
    // Real time/identities in normal games. The opt-in development capture player
    // has an isolated save and fixed entropy; no Unity API runs in initializers.
    public static partial class RuntimeEntropy
    {
#if DEVELOPMENT_BUILD && UNITY_STANDALONE_WIN && !UNITY_EDITOR
        public static readonly bool Capture = Array.IndexOf(Environment.GetCommandLineArgs(), "--draglab-deterministic-capture") >= 0
            && (Array.IndexOf(Environment.GetCommandLineArgs(), "--draglab-verify") >= 0
                || Array.IndexOf(Environment.GetCommandLineArgs(), "--draglab-bench-verify") >= 0
                || Array.IndexOf(Environment.GetCommandLineArgs(), "--draglab-driving-verify") >= 0);
#else
        public static readonly bool Capture = false;
#endif
        static readonly Dictionary<string,int> sequences = new Dictionary<string,int>();
#if DEVELOPMENT_BUILD && UNITY_STANDALONE_WIN && !UNITY_EDITOR
        static volatile ScopedUtcClock scopedUtcClock;

        internal sealed class ScopedUtcClock : IDisposable
        {
            readonly ScopedUtcClock previous;
            readonly object gate = new object();
            bool disposed;
            DateTime current;

            internal ScopedUtcClock(DateTime start, ScopedUtcClock previous)
            { current = DateTime.SpecifyKind(start, DateTimeKind.Utc); this.previous = previous; }

            internal DateTime Current { get { lock (gate) return current; } }
            internal void Advance(TimeSpan amount)
            {
                if (disposed) throw new ObjectDisposedException(nameof(ScopedUtcClock));
                lock (gate) current = current.Add(amount);
            }

            public void Dispose()
            {
                if (disposed) return;
                if (!ReferenceEquals(scopedUtcClock, this))
                    throw new InvalidOperationException("Scoped rebuild clock must be disposed in stack order.");
                scopedUtcClock = previous;
                disposed = true;
            }
        }

        internal static ScopedUtcClock BeginScopedRebuildClock()
        {
            var args = Environment.GetCommandLineArgs();
            int verifyAt = Array.IndexOf(args, "--draglab-verify");
            string normalized = verifyAt >= 0 && verifyAt + 1 < args.Length
                ? Path.GetFullPath(args[verifyAt + 1]).Replace('\\', '/') : "";
            if (!Capture || Array.IndexOf(args, "--draglab-rebuild-scoped-only-verify") < 0 ||
                verifyAt < 0 || verifyAt + 1 >= args.Length ||
                normalized.IndexOf("/reports/player-fixtures/", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException("The controllable clock is limited to the isolated deterministic native rebuild fixture.");
            var clock = new ScopedUtcClock(UtcNow, scopedUtcClock);
            scopedUtcClock = clock;
            return clock;
        }
#endif
        // Optional diagnostic implementation is absent from release players.
        static partial void ObserveGeneratedIdentity(string scope,Guid value);
        public static DateTime UtcNow
        {
            get
            {
#if DEVELOPMENT_BUILD && UNITY_STANDALONE_WIN && !UNITY_EDITOR
                var clock = scopedUtcClock;
                if (clock != null) return clock.Current;
#endif
                return Capture ? new DateTime(2026,10,16,12,0,0,DateTimeKind.Utc) : DateTime.UtcNow;
            }
        }
        public static Guid NewGuid(string scope = "identity")
        {
            Guid value;
            if (!Capture) value=Guid.NewGuid();
            else lock(sequences) {
                sequences.TryGetValue(scope,out int next);sequences[scope]=++next;
                using(var hash=MD5.Create()) value=new Guid(hash.ComputeHash(Encoding.UTF8.GetBytes(scope+"/"+next)));
            }
            ObserveGeneratedIdentity(scope,value);
            return value;
        }
        public static int MarketSeed => Capture ? 16102026 : Guid.NewGuid().GetHashCode();
    }
}

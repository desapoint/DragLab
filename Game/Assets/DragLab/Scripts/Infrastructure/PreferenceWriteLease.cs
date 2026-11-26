using System;
using System.Threading;

namespace DragLab.Infrastructure
{
    // One process-wide lease serializes preference writers and stays bound to its owner thread.
    internal sealed class PreferenceWriteLease
    {
        static readonly object gate = new object();
        static PreferenceWriteLease current;

        readonly int ownerThreadId;
        bool released;

        PreferenceWriteLease(int threadId)
        {
            ownerThreadId = threadId;
        }

        internal static bool IsHeld
        {
            get
            {
                lock (gate)
                    return current != null;
            }
        }

        internal static bool TryAcquire(out PreferenceWriteLease lease)
        {
            lock (gate)
            {
                if (current != null)
                {
                    lease = null;
                    return false;
                }

                lease = new PreferenceWriteLease(Thread.CurrentThread.ManagedThreadId);
                current = lease;
                return true;
            }
        }

        internal void RequireOwner()
        {
            lock (gate)
            {
                if (!ReferenceEquals(current, this) || released)
                    throw new InvalidOperationException("The preference write lease is no longer active.");
                if (Thread.CurrentThread.ManagedThreadId != ownerThreadId)
                    throw new InvalidOperationException("The preference write lease can only be used by its owner thread.");
            }
        }

        internal void Release()
        {
            lock (gate)
            {
                if (!ReferenceEquals(current, this) || released)
                    throw new InvalidOperationException("The preference write lease is no longer active.");
                if (Thread.CurrentThread.ManagedThreadId != ownerThreadId)
                    throw new InvalidOperationException("The preference write lease can only be released by its owner thread.");

                released = true;
                current = null;
            }
        }
    }
}

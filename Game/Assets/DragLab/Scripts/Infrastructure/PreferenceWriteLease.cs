using System;
using System.Threading;

namespace DragLab.Infrastructure
{
    // One process-wide lease serializes preference writers and stays bound to its owner thread.
    internal sealed class PreferenceWriteLease
    {
        internal const string BusyMessage = "A settings write still needs to finish.";

        static readonly object gate = new object();
        static PreferenceWriteLease current;

        readonly int ownerThreadId;
        bool released;
        bool readFenced;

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

        internal static bool IsReadFenced
        {
            get
            {
                lock (gate)
                    return current != null && current.readFenced;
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
                CheckOwner();
        }

        internal void FenceReaders()
        {
            lock (gate)
            {
                CheckOwner();
                readFenced = true;
            }
        }

        internal void Release()
        {
            lock (gate)
            {
                CheckOwner();
                released = true;
                current = null;
            }
        }

        void CheckOwner()
        {
            if (!ReferenceEquals(current, this) || released)
                throw new InvalidOperationException("The preference write lease is no longer active.");
            if (Thread.CurrentThread.ManagedThreadId != ownerThreadId)
                throw new InvalidOperationException("The preference write lease can only be used by its owner thread.");
        }
    }
}

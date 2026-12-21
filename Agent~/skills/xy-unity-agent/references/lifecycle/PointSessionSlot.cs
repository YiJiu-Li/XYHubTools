// Optional template. Put a single instance on the main-thread owner of the shared slot.
// Each Enter returns a different ticket. Never look up the current ticket inside a continuation.
using System;
using System.Threading;

namespace XY.Lifecycle
{
    public sealed class PointSessionSlot<T> where T : class
    {
        public sealed class Ticket
        {
            internal readonly CancellationTokenSource Source = new CancellationTokenSource();
            public readonly CancellationToken Token;
            internal Ticket() { Token = Source.Token; }
        }

        readonly Func<T> read;
        readonly Action<T> write;
        readonly Func<T, bool> usable;
        Ticket current;
        T baseline, lastWrite;
        bool owns;

        // For UnityEngine.Object use x => x != null to include native object destruction.
        public PointSessionSlot(Func<T> read, Action<T> write, Func<T, bool> usable)
        {
            this.read = read ?? throw new ArgumentNullException(nameof(read));
            this.write = write ?? throw new ArgumentNullException(nameof(write));
            this.usable = usable ?? throw new ArgumentNullException(nameof(usable));
        }

        public Ticket Enter()
        {
            var previous = current;
            var next = new Ticket();
            current = next;
            if (previous != null) Retire(previous);
            return next;
        }

        public bool CanContinue(Ticket ticket, bool componentAlive) =>
            ticket != null && ReferenceEquals(ticket, current) && !ticket.Token.IsCancellationRequested && componentAlive;

        public bool TryAssign(Ticket ticket, T result, bool componentAlive)
        {
            if (!CanContinue(ticket, componentAlive) || !usable(result)) return false;
            var before = read();
            if (owns && !ReferenceEquals(before, lastWrite)) return false;
            write(result);
            if (!ReferenceEquals(read(), result)) return false;
            if (!owns) baseline = before;
            lastWrite = result;
            owns = true;
            return true;
        }

        public void Exit(Ticket ticket)
        {
            if (ticket == null || !ReferenceEquals(ticket, current)) return;
            current = null;
            Retire(ticket);
        }

        void Retire(Ticket ticket)
        {
            var restore = baseline;
            var written = lastWrite;
            bool owned = owns;
            owns = false;
            baseline = lastWrite = null;
            // Revoke first, before user cancellation callbacks can start another entry.
            try
            {
                if (owned && ReferenceEquals(read(), written) && (ReferenceEquals(restore, null) || usable(restore)))
                    write(restore);
            }
            finally
            {
                try { ticket.Source.Cancel(); }
                finally { ticket.Source.Dispose(); }
            }
        }
    }
}

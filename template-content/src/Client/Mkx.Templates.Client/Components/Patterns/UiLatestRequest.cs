namespace Mkx.Templates.Client.Components.Patterns;

/// <summary>A small, opt-in latest-request gate. Cancellation is advisory; only the current ticket may update UI.</summary>
public sealed class UiLatestRequest : IDisposable
{
    private readonly object _gate = new();
    private Ticket? _current;
    private bool _disposed;

    public Ticket Begin(CancellationToken cancellation = default)
    {
        Ticket? previous;
        Ticket next;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            next = new Ticket(this, cancellation);
            previous = _current;
            _current = next;
        }
        previous?.Cancel();
        return next;
    }

    public void Invalidate()
    {
        Ticket? previous;
        lock (_gate)
        {
            previous = _current;
            _current = null;
        }
        previous?.Cancel();
    }

    private bool IsCurrent(Ticket ticket)
    {
        lock (_gate) return !_disposed && ReferenceEquals(_current, ticket) && !ticket.Token.IsCancellationRequested;
    }

    private void Complete(Ticket ticket)
    {
        lock (_gate)
            if (ReferenceEquals(_current, ticket)) _current = null;
    }

    public void Dispose()
    {
        Ticket? previous;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            previous = _current;
            _current = null;
        }
        previous?.Cancel();
    }

    public sealed class Ticket : IDisposable
    {
        private readonly UiLatestRequest _owner;
        private readonly CancellationTokenSource _source;
        private readonly object _gate = new();
        private bool _cancelling;
        private bool _released;
        public CancellationToken Token { get; }
        public bool IsCurrent => _owner.IsCurrent(this);

        internal Ticket(UiLatestRequest owner, CancellationToken cancellation)
        {
            _owner = owner;
            _source = cancellation.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellation)
                : new CancellationTokenSource();
            Token = _source.Token;
        }

        internal void Cancel()
        {
            lock (_gate)
            {
                if (_released || _cancelling) return;
                _cancelling = true;
            }
            try { _source.Cancel(); }
            catch (AggregateException) { /* A provider's cancellation callback must not block a new request. */ }
            finally
            {
                lock (_gate)
                {
                    _cancelling = false;
                    if (_released) _source.Dispose();
                }
            }
        }

        public void Dispose()
        {
            _owner.Complete(this);
            lock (_gate)
            {
                if (_released) return;
                _released = true;
                if (!_cancelling) _source.Dispose();
            }
        }
    }
}

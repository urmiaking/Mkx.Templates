using System.Data.Common;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace Mkx.Templates.Infrastructure.Auditing;

internal sealed class AuditCommitInterceptor(IAuditChangeNotifier notifier) : DbTransactionInterceptor
{
    private Guid? _pendingTransaction;

    public void AuditSaved(DbContext context)
    {
        if (context.Database.CurrentTransaction is { } transaction)
        {
            _pendingTransaction = transaction.TransactionId;
        }
        else if (Transaction.Current is { } ambient)
        {
            ambient.TransactionCompleted += (_, args) =>
            {
                if (args.Transaction?.TransactionInformation.Status == TransactionStatus.Committed)
                    notifier.NotifyCommitted();
            };
        }
        else
        {
            notifier.NotifyCommitted();
        }
    }

    public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
    {
        if (_pendingTransaction != eventData.TransactionId) return;
        _pendingTransaction = null;
        notifier.NotifyCommitted();
    }

    public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        TransactionCommitted(transaction, eventData);
        return Task.CompletedTask;
    }
}

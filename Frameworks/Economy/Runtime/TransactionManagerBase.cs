using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Com.Scheherazade.Common.ItemDatabase;
using Com.Scheherazade.Common.Logging;
using Com.Scheherazade.Common.Singleton;
using UnityEngine;
using InventoryDatabase = Com.Scheherazade.Common.ItemDatabase.ItemDatabase;

namespace Com.Scheherazade.Economy
{
    [DisallowMultipleComponent]
    [AddComponentMenu("Scheherazade/Economy/Transaction Manager")]
    public abstract class TransactionManagerBase<T> : SingletonBehavior<T>
        where T : TransactionManagerBase<T>
    {
        public event Action<TransactionResult> TransactionCompleted;

        public bool CheckTransactionPerformable(Transaction transaction)
        {
            return CheckTransactionsPerformable(new[] { transaction });
        }

        public bool CheckTransactionsPerformable(IEnumerable<Transaction> transactions)
        {
            try
            {
                ItemDatabaseWriteContext context = InventoryDatabase.CreateWriteContext();
                InventoryExchangeRequest request = EconomyTransactionCompiler.Compile(transactions, context);
                return InventoryDatabase.PreviewExchange(request).Succeeded;
            }
            catch (ArgumentException) { return false; }
            catch (FormatException) { return false; }
            catch (OverflowException) { return false; }
            catch (ItemDatabaseException) { return false; }
        }

        public async Task<TransactionResult> PerformTransactionsAsync(
            IEnumerable<Transaction> transactions,
            ItemDatabaseWriteContext context,
            CancellationToken cancellationToken = default)
        {
            InventoryExchangeRequest request;
            try { request = EconomyTransactionCompiler.Compile(transactions, context); }
            catch (ArgumentException exception) { return new TransactionResult(null, exception.Message); }
            catch (FormatException exception) { return new TransactionResult(null, exception.Message); }
            catch (OverflowException exception) { return new TransactionResult(null, exception.Message); }

            ItemOperationResult operation = await InventoryDatabase.ExecuteExchangeAsync(request, context, cancellationToken);
            var result = new TransactionResult(operation);
            if (!operation.WasReplay) NotifyCompleted(result);
            return result;
        }

        private void NotifyCompleted(TransactionResult result)
        {
            Action<TransactionResult> handlers = TransactionCompleted;
            if (handlers == null) return;
            foreach (Action<TransactionResult> handler in handlers.GetInvocationList())
            {
                try { handler(result); }
                catch (Exception exception)
                {
                    QuickLog.Error<TransactionManagerBase<T>>("Transaction observer failed after completion: {0}", exception);
                }
            }
        }
    }
}

using System;
using System.Collections.Generic;
using Com.Scheherazade.Common.ItemDatabase;

namespace Com.Scheherazade.Economy
{
    public static class EconomyTransactionCompiler
    {
        public static InventoryExchangeRequest Compile(
            IEnumerable<Transaction> transactions,
            ItemDatabaseWriteContext context)
        {
            if (transactions == null) throw new ArgumentNullException(nameof(transactions));
            if (string.IsNullOrWhiteSpace(context.OperationId)) throw new ArgumentException("A stable operation context is required.");
            var costs = new List<InventoryCost>();
            var rewards = new List<AddItemRequest>();
            int transactionCount = 0;
            foreach (Transaction transaction in transactions)
            {
                if (++transactionCount > 128) throw new ArgumentException("Too many transactions in one exchange.");
                if (transaction == null) throw new ArgumentException("A transaction reference is missing.");
                foreach (TransactionItem cost in transaction.Costs ?? Array.Empty<TransactionItem>())
                {
                    int quantity = ValidateItem(cost);
                    costs.Add(new InventoryCost(cost.ItemDefinition.ItemId, quantity));
                    if (costs.Count > 128) throw new ArgumentException("Too many exchange costs.");
                }
                foreach (TransactionItem reward in transaction.Rewards ?? Array.Empty<TransactionItem>())
                {
                    int quantity = ValidateItem(reward);
                    DateTime? expiry = GetExpiry(reward, context.IssuedAtUtc);
                    ITagData[] tags = expiry.HasValue
                        ? new ITagData[] { new ExpirableData { expiresAt = expiry.Value } }
                        : Array.Empty<ITagData>();
                    rewards.Add(new AddItemRequest(
                        reward.ItemDefinition.ItemId,
                        quantity,
                        requestedKey: $"{context.OperationId}:{rewards.Count}",
                        createdAtUtc: context.IssuedAtUtc,
                        initialTags: tags
                    ));
                    if (rewards.Count > 128) throw new ArgumentException("Too many exchange rewards.");
                }
            }
            if (transactionCount == 0) throw new ArgumentException("An exchange needs at least one transaction.");
            return new InventoryExchangeRequest(costs, rewards);
        }

        private static int ValidateItem(TransactionItem item)
        {
            if (item == null || item.ItemDefinition == null || string.IsNullOrWhiteSpace(item.ItemDefinition.ItemId))
            {
                throw new ArgumentException("An exchange contains a missing item definition.");
            }
            int quantity = item.Count;
            if (quantity <= 0) throw new ArgumentException("Exchange quantities must be positive.");
            return quantity;
        }

        private static DateTime? GetExpiry(TransactionItem item, DateTime issuedAtUtc)
        {
            switch (item.ExpiryMode)
            {
                case ExpirationMode.NoExpiration:
                    return null;
                case ExpirationMode.AtDate:
                    return item.ExpiryDate ?? throw new ArgumentException("An expiry date is required.");
                case ExpirationMode.AfterDuration:
                    TimeSpan duration = item.ExpiryDuration ?? throw new ArgumentException("An expiry duration is required.");
                    if (duration <= TimeSpan.Zero) throw new ArgumentException("Expiry duration must be positive.");
                    return issuedAtUtc.Add(duration);
                default:
                    throw new ArgumentException("Unknown reward expiration mode.");
            }
        }
    }
}

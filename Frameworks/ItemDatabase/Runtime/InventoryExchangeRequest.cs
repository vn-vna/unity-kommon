using System;
using System.Collections.Generic;

namespace Com.Scheherazade.Common.ItemDatabase
{
    public readonly struct InventoryCost
    {
        public string ItemId { get; }
        public int Quantity { get; }

        public InventoryCost(string itemId, int quantity)
        {
            ItemId = itemId;
            Quantity = quantity;
        }
    }

    public sealed class InventoryExchangeRequest
    {
        public IReadOnlyList<InventoryCost> Costs { get; }
        public IReadOnlyList<AddItemRequest> Rewards { get; }

        public InventoryExchangeRequest(
            IEnumerable<InventoryCost> costs,
            IEnumerable<AddItemRequest> rewards)
        {
            Costs = Array.AsReadOnly(Capture(costs));
            Rewards = Array.AsReadOnly(Capture(rewards));
        }

        private static T[] Capture<T>(IEnumerable<T> source)
        {
            if (source == null) return Array.Empty<T>();
            var result = new List<T>();
            foreach (T entry in source)
            {
                if (result.Count >= ItemDatabaseLimits.MaxBatchEntries)
                {
                    throw new ArgumentException("Inventory batch exceeds the entry limit.");
                }

                result.Add(entry);
            }

            return result.ToArray();
        }
    }
}

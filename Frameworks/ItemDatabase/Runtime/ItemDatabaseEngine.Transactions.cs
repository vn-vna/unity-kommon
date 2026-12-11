using System;
using System.Collections.Generic;

namespace Com.Scheherazade.Common.ItemDatabase
{
    public partial class ItemDatabaseEngine
    {
        public long GetQuantity(string itemId)
        {
            if (string.IsNullOrWhiteSpace(itemId)) return 0;
            lock (_stateLock)
            {
                long quantity = 0;
                DateTime now = _utcNow();
                foreach (InventoryItem item in _items.Values)
                {
                    if (item.itemId == itemId && !IsExpiredLocked(item.key, now))
                    {
                        quantity = checked(quantity + GetStackQuantityLocked(item.key));
                    }
                }

                return quantity;
            }
        }

        internal ItemDatabaseEngine CreateWorkingCopy()
        {
            lock (_stateLock)
            {
                var copy = new ItemDatabaseEngine(_definitions, _utcNow)
                {
                    _items = new Dictionary<string, InventoryItem>(_items, StringComparer.Ordinal),
                    _tags = new Dictionary<string, Dictionary<Type, string>>(StringComparer.Ordinal),
                    _quarantine = new List<QuarantinedInventoryItem>(),
                    _mutationVersion = _mutationVersion,
                    _acknowledgedVersion = _acknowledgedVersion,
                    _requiresLegacyBackup = _requiresLegacyBackup
                };
                foreach (var entry in _tags)
                {
                    copy._tags.Add(entry.Key, new Dictionary<Type, string>(entry.Value));
                }
                foreach (var entry in _quarantine) copy._quarantine.Add(CloneQuarantineEntry(entry));
                return copy;
            }
        }

        internal void SetPreparedRevision(long revision)
        {
            _mutationVersion = revision;
            _acknowledgedVersion = revision;
            _requiresLegacyBackup = false;
        }

        internal void Publish(ItemDatabaseEngine prepared, long expectedRevision)
        {
            lock (_stateLock)
            {
                if (_mutationVersion != expectedRevision)
                {
                    throw new InvalidOperationException("The committed inventory changed during persistence.");
                }

                _items = prepared._items;
                _tags = prepared._tags;
                _quarantine = prepared._quarantine;
                _mutationVersion = prepared._mutationVersion;
                _acknowledgedVersion = prepared._acknowledgedVersion;
                _requiresLegacyBackup = false;
            }
            NotifyMutation(_mutationVersion);
        }

        internal ItemOperationResult CheckExpectedTag(string key, string expectedItemId,
            CapturedTagData expected, bool validateWholeItem = false)
        {
            lock (_stateLock)
            {
                ItemOperationResult validation = ValidateTagMutationLocked(key, expected.TagDefinitionType, expected);
                if (validation != null) return validation;
                if (!string.Equals(_items[key].itemId, expectedItemId, StringComparison.Ordinal)
                    || !_tags[key].TryGetValue(expected.TagDefinitionType, out string json)
                    || !string.Equals(json, expected.Json, StringComparison.Ordinal))
                {
                    return ItemOperationResult.Rejected(ItemDatabaseErrorCode.RevisionConflict,
                        "The target item ID or stored tag does not match the expected value.", _mutationVersion);
                }

                if (validateWholeItem)
                {
                    Dictionary<Type, string> tags = _tags[key];
                    ItemDefinition definition = GetDefinitionLocked(_items[key].itemId);
                    if (FindTagDefinition<StackableTag>(definition) != null && !tags.ContainsKey(typeof(StackableTag)))
                    {
                        return ItemOperationResult.Rejected(ItemDatabaseErrorCode.InvalidTagData,
                            "The target definition now requires stack data.", _mutationVersion);
                    }

                    foreach (KeyValuePair<Type, string> tag in tags)
                    {
                        Type dataType = TagDataRegistry.GetDataType(tag.Key);
                        if (dataType == null)
                        {
                            return ItemOperationResult.Rejected(ItemDatabaseErrorCode.InvalidTagData,
                                "A stored target tag no longer has a payload mapping.", _mutationVersion);
                        }

                        validation = ValidateTagMutationLocked(key, tag.Key,
                            new CapturedTagData(tag.Key, dataType, tag.Value));
                        if (validation != null) return validation;
                    }
                }

                return ItemOperationResult.NoChange(_mutationVersion);
            }
        }

        internal ItemOperationResult CheckNewItemRequest(AddItemRequest request)
        {
            if (request == null || !request.HasExplicitKey)
            {
                return ItemOperationResult.Rejected(ItemDatabaseErrorCode.InvalidItemKey,
                    "A new item with an explicit key is required.", _mutationVersion);
            }

            if (!request.HasExplicitCreatedAt)
            {
                return ItemOperationResult.Rejected(ItemDatabaseErrorCode.InvalidOperationContext,
                    "The new item must specify its creation timestamp.", _mutationVersion);
            }

            if (request.Quantity != 1)
            {
                return ItemOperationResult.Rejected(ItemDatabaseErrorCode.InvalidQuantity,
                    "The new item must have quantity one.", _mutationVersion);
            }

            foreach (QuarantinedInventoryItem entry in _quarantine)
            {
                if (string.Equals(entry.item.key, request.RequestedKey, StringComparison.Ordinal))
                {
                    return ItemOperationResult.Rejected(ItemDatabaseErrorCode.DuplicateItemKey,
                        "The new item key is reserved by a quarantined item.", _mutationVersion);
                }
            }

            if (!string.IsNullOrWhiteSpace(request.ItemId)
                && FindTagDefinition<StackableTag>(GetDefinitionLocked(request.ItemId)) != null)
            {
                return ItemOperationResult.Rejected(ItemDatabaseErrorCode.ImmutableStackIdentity,
                    "The new item must not be stackable.", _mutationVersion);
            }

            return ItemOperationResult.NoChange(_mutationVersion);
        }

        internal ItemOperationResult ApplyConsume(string itemId, int quantity)
        {
            if (string.IsNullOrWhiteSpace(itemId) || !_definitions.ContainsKey(itemId))
            {
                return ItemOperationResult.Rejected(ItemDatabaseErrorCode.DefinitionNotFound, "Unknown item ID.");
            }
            if (quantity <= 0)
            {
                return ItemOperationResult.Rejected(ItemDatabaseErrorCode.InvalidQuantity, "Quantity must be positive.");
            }
            if (GetQuantity(itemId) < quantity)
            {
                return ItemOperationResult.Rejected(ItemDatabaseErrorCode.InsufficientQuantity, "Insufficient quantity.");
            }

            var candidates = new List<InventoryItem>();
            DateTime now = _utcNow();
            foreach (InventoryItem item in _items.Values)
            {
                if (item.itemId == itemId && !IsExpiredLocked(item.key, now)) candidates.Add(item);
            }
            candidates.Sort((left, right) =>
            {
                int expiry = Nullable.Compare(GetExpiryLocked(left.key), GetExpiryLocked(right.key));
                if (!GetExpiryLocked(left.key).HasValue && GetExpiryLocked(right.key).HasValue) return 1;
                if (GetExpiryLocked(left.key).HasValue && !GetExpiryLocked(right.key).HasValue) return -1;
                if (expiry != 0) return expiry;
                int created = left.createdAt.CompareTo(right.createdAt);
                return created != 0 ? created : string.CompareOrdinal(left.key, right.key);
            });

            var deltas = new List<ItemStackDelta>();
            int remaining = quantity;
            foreach (InventoryItem item in candidates)
            {
                int amount = Math.Min(remaining, GetStackQuantityLocked(item.key));
                ItemOperationResult result = ApplyRemoveQuantity(item.key, amount);
                if (!result.Succeeded) return result;
                foreach (ItemStackDelta delta in result.Deltas) deltas.Add(delta);
                remaining -= amount;
                if (remaining == 0) break;
            }
            return ItemOperationResult.Success(_mutationVersion, deltas.ToArray());
        }

        internal ItemOperationResult ValidateExchange(InventoryExchangeRequest request)
        {
            if (request == null)
            {
                return ItemOperationResult.Rejected(ItemDatabaseErrorCode.InvalidQuantity, "Exchange is required.");
            }
            var totals = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (InventoryCost cost in request.Costs)
            {
                if (string.IsNullOrWhiteSpace(cost.ItemId) || !_definitions.ContainsKey(cost.ItemId))
                {
                    return ItemOperationResult.Rejected(ItemDatabaseErrorCode.DefinitionNotFound, "Unknown cost item.");
                }
                if (cost.Quantity <= 0)
                {
                    return ItemOperationResult.Rejected(ItemDatabaseErrorCode.InvalidQuantity, "Costs must be positive.");
                }
                totals.TryGetValue(cost.ItemId, out long current);
                totals[cost.ItemId] = checked(current + cost.Quantity);
            }
            foreach (var cost in totals)
            {
                if (cost.Value > GetQuantity(cost.Key))
                {
                    return ItemOperationResult.Rejected(ItemDatabaseErrorCode.InsufficientQuantity, $"Insufficient '{cost.Key}'.");
                }
            }
            return ItemOperationResult.NoChange(_mutationVersion);
        }

        internal ItemOperationResult ApplyExchange(InventoryExchangeRequest request)
        {
            ItemOperationResult validation = ValidateExchange(request);
            if (!validation.Succeeded) return validation;
            var deltas = new List<ItemStackDelta>();
            foreach (InventoryCost cost in request.Costs)
            {
                ItemOperationResult result = ApplyConsume(cost.ItemId, cost.Quantity);
                if (!result.Succeeded) return result;
                foreach (ItemStackDelta delta in result.Deltas) deltas.Add(delta);
            }
            foreach (AddItemRequest reward in request.Rewards)
            {
                ItemOperationResult result = ApplyAdd(reward);
                if (!result.Succeeded) return result;
                foreach (ItemStackDelta delta in result.Deltas) deltas.Add(delta);
            }
            return deltas.Count > 0
                ? ItemOperationResult.Success(_mutationVersion, deltas.ToArray())
                : ItemOperationResult.NoChange(_mutationVersion);
        }
    }
}

using System;
using System.Reflection;
using System.Threading.Tasks;
using Com.Scheherazade.Common.ItemDatabase;
using Com.Scheherazade.Common.ItemDatabase.Tests;
using NUnit.Framework;

namespace Com.Scheherazade.Economy.Tests
{
    public sealed class EconomyTransactionTests
    {
        private InventoryTestHarness _inventory;

        [SetUp]
        public async Task SetUp() => _inventory = await InventoryTestHarness.CreateAsync();

        [TearDown]
        public async Task TearDown()
        {
            await _inventory.StopAsync();
            _inventory.Dispose();
        }

        private Transaction Transaction(TransactionItem[] costs, TransactionItem[] rewards)
        {
            Transaction transaction = _inventory.Create<Transaction>();
            typeof(Transaction).GetField("costs", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(transaction, costs);
            typeof(Transaction).GetField("reward", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(transaction, rewards);
            return transaction;
        }

        [Test]
        public async Task CostsAndRewards_UseOneCurrentInventoryCommit()
        {
            await _inventory.AddAsync(10);
            ItemDatabaseWriteContext context = _inventory.Syncer.CreateContext("purchase");
            Transaction transaction = Transaction(
                new[] { new TransactionItem(_inventory.Coin, 2), new TransactionItem(_inventory.Coin, 3) },
                new[] { new TransactionItem(_inventory.Booster, 2) }
            );
            InventoryExchangeRequest request = EconomyTransactionCompiler.Compile(new[] { transaction }, context);
            ItemOperationResult operation = await _inventory.ExchangeAsync(request, context);
            Assert.That(new TransactionResult(operation).Success, Is.True);
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(5));
            Assert.That(_inventory.Engine.GetQuantity("booster"), Is.EqualTo(2));
        }

        [Test]
        public async Task CombinedCosts_CannotOverspendAcrossTransactions()
        {
            await _inventory.AddAsync(10);
            ItemDatabaseWriteContext context = _inventory.Syncer.CreateContext();
            Transaction transaction = Transaction(new[] { new TransactionItem(_inventory.Coin, 6) }, new[] { new TransactionItem(_inventory.Booster, 1) });
            InventoryExchangeRequest request = EconomyTransactionCompiler.Compile(new[] { transaction, transaction }, context);
            ItemOperationResult result = await _inventory.ExchangeAsync(request, context);
            Assert.That(new TransactionResult(result).Success, Is.False);
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(10));
            Assert.That(_inventory.Engine.GetQuantity("booster"), Is.Zero);
        }

        [Test]
        public async Task RecompilingSameContext_IsAnIdempotentRetry()
        {
            await _inventory.AddAsync(10);
            ItemDatabaseWriteContext context = _inventory.Syncer.CreateContext("stable-purchase");
            Transaction transaction = Transaction(new[] { new TransactionItem(_inventory.Coin, 3) }, new[] { new TransactionItem(_inventory.Booster, 2) });
            await _inventory.ExchangeAsync(EconomyTransactionCompiler.Compile(new[] { transaction }, context), context);
            ItemOperationResult repeated = await _inventory.ExchangeAsync(EconomyTransactionCompiler.Compile(new[] { transaction }, context), context);
            Assert.That(repeated.WasReplay, Is.True);
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(7));
            Assert.That(_inventory.Engine.GetQuantity("booster"), Is.EqualTo(2));
        }

        [Test]
        public void DurationExpiry_IsAnchoredToTheStableContext()
        {
            var context = new ItemDatabaseWriteContext(_inventory.Syncer.StoreId, 0, "timed", _inventory.Now);
            Transaction transaction = Transaction(Array.Empty<TransactionItem>(), new[]
            {
                new TransactionItem(_inventory.Coin, 1, TimeSpan.FromMinutes(5))
            });
            InventoryExchangeRequest request = EconomyTransactionCompiler.Compile(new[] { transaction }, context);
            var expiry = (ExpirableData)request.Rewards[0].InitialTags[0];
            Assert.That(expiry.expiresAt, Is.EqualTo(_inventory.Now.AddMinutes(5)));
            Assert.That(request.Rewards[0].RequestedKey, Is.EqualTo("timed:0"));
        }

        [TestCase(0)]
        [TestCase(-1)]
        public void InvalidQuantity_IsRejectedBeforeAnyExecution(int quantity)
        {
            Transaction transaction = Transaction(new[] { new TransactionItem(_inventory.Coin, quantity) }, Array.Empty<TransactionItem>());
            Assert.Throws<ArgumentException>(() => EconomyTransactionCompiler.Compile(new[] { transaction }, _inventory.Syncer.CreateContext()));
        }

        [Test]
        public void MissingInputs_AreRejected()
        {
            ItemDatabaseWriteContext context = _inventory.Syncer.CreateContext();
            Assert.Throws<ArgumentNullException>(() => EconomyTransactionCompiler.Compile(null, context));
            Assert.Throws<ArgumentException>(() => EconomyTransactionCompiler.Compile(Array.Empty<Transaction>(), context));
            Assert.Throws<ArgumentException>(() => EconomyTransactionCompiler.Compile(new Transaction[] { null }, context));
            Transaction invalid = Transaction(Array.Empty<TransactionItem>(), new[] { new TransactionItem(null, 1) });
            Assert.Throws<ArgumentException>(() => EconomyTransactionCompiler.Compile(new[] { invalid }, context));
        }

        [Test]
        public async Task UnknownRewardDefinition_DoesNotCharge()
        {
            await _inventory.AddAsync(10);
            ItemDefinition unknown = _inventory.Definition("not-in-catalog", 10, false);
            Transaction transaction = Transaction(new[] { new TransactionItem(_inventory.Coin, 5) }, new[] { new TransactionItem(unknown, 1) });
            ItemDatabaseWriteContext context = _inventory.Syncer.CreateContext();
            ItemOperationResult result = await _inventory.ExchangeAsync(EconomyTransactionCompiler.Compile(new[] { transaction }, context), context);
            Assert.That(result.ErrorCode, Is.EqualTo(ItemDatabaseErrorCode.DefinitionNotFound));
            Assert.That(_inventory.Engine.GetQuantity("coin"), Is.EqualTo(10));
        }

        [Test]
        public void FreshDatabases_InitializeWithoutSerializationCallbacks()
        {
            Assert.That(_inventory.Create<TransactionDatabase>().TransactionMapping.Count, Is.Zero);
            Assert.That(_inventory.Create<InAppPurchaseDatabase>().PackMapping.Count, Is.Zero);
        }

        [Test]
        public void PreviewResult_IsNotDurableSuccess()
        {
            ItemOperationResult preview = _inventory.Engine.CreateWorkingCopy().ApplyExchange(
                new InventoryExchangeRequest(null, new[] { new AddItemRequest("coin", 1) })
            );
            Assert.That(preview.Succeeded, Is.True);
            Assert.That(new TransactionResult(preview).Success, Is.False);
        }
    }
}

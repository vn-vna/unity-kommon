using NUnit.Framework;

namespace Com.Scheherazade.Common.ItemDatabase.Tests
{
    public sealed class ItemDatabaseKeyStatusTests
    {
        [Test]
        public void RawKeyStatus_SeparatesMissingAndQuarantineAtTheExpectedRevision()
        {
            var state = new ItemDatabaseState { revision = 7 };
            state.items.Add(new InventoryItem("occupied", "item"));
            state.items.Add(new InventoryItem("collision", "item"));
            state.quarantine.Add(new QuarantinedInventoryItem { item = new InventoryItem("hidden", "item") });
            state.quarantine.Add(new QuarantinedInventoryItem { item = new InventoryItem("collision", "item") });
            var engine = new ItemDatabaseEngine();
            engine.Hydrate(state);

            Assert.That(engine.GetItem("hidden"), Is.Null);
            Assert.That(engine.ReadKeyStatus("hidden", 7), Is.EqualTo(ItemDatabaseKeyStatus.Quarantined));
            Assert.That(engine.ReadKeyStatus("collision", 7), Is.EqualTo(ItemDatabaseKeyStatus.Quarantined));
            Assert.That(engine.ReadKeyStatus("occupied", 7), Is.EqualTo(ItemDatabaseKeyStatus.Occupied));
            Assert.That(engine.ReadKeyStatus("Hidden", 7), Is.EqualTo(ItemDatabaseKeyStatus.Missing));
            Assert.That(engine.ReadKeyStatus("missing", 6), Is.EqualTo(ItemDatabaseKeyStatus.Unknown));
            Assert.That(engine.ReadKeyStatus("", 7), Is.EqualTo(ItemDatabaseKeyStatus.Unknown));
            Assert.That(engine.MutationVersion, Is.EqualTo(7));
        }
    }
}

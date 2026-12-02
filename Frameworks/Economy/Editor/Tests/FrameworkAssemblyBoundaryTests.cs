using System.Linq;
using Com.Scheherazade.Common.ItemDatabase;
using Com.Scheherazade.Common.Singleton;
using NUnit.Framework;

namespace Com.Scheherazade.Economy.Tests
{
    public sealed class FrameworkAssemblyBoundaryTests
    {
        [Test]
        public void Economy_UsesCurrentItemDatabase_NotPreviousItemSystem()
        {
            string[] references = typeof(Transaction).Assembly.GetReferencedAssemblies().Select(assembly => assembly.Name).ToArray();
            Assert.That(references, Does.Contain("Com.Scheherazade.ItemDatabase"));
            Assert.That(references, Does.Not.Contain("Com.Scheherazade.ItemSystem"));
            Assert.That(typeof(TransactionItem).GetProperty(nameof(TransactionItem.ItemDefinition)).PropertyType, Is.EqualTo(typeof(ItemDefinition)));
        }

        [Test]
        public void Common_DoesNotReferenceInventoryOrEconomy()
        {
            string[] references = typeof(SingletonBehavior<>).Assembly.GetReferencedAssemblies().Select(assembly => assembly.Name).ToArray();
            Assert.That(references, Does.Not.Contain("Com.Scheherazade.ItemDatabase"));
            Assert.That(references, Does.Not.Contain("Com.Scheherazade.Economy"));
        }

        [Test]
        public void Inventory_DoesNotReferenceEconomy()
        {
            string[] references = typeof(ItemDatabaseEngine).Assembly.GetReferencedAssemblies().Select(assembly => assembly.Name).ToArray();
            Assert.That(references, Does.Not.Contain("Com.Scheherazade.Economy"));
        }
    }
}

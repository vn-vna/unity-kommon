using Com.Scheherazade.Common.ItemDatabase;

namespace Com.Scheherazade.Economy
{
    public sealed class TransactionResult
    {
        public ItemOperationResult Operation { get; }
        public bool Success => Operation != null && Operation.Succeeded && Operation.IsDurable;
        public string ErrorMessage { get; }

        internal TransactionResult(ItemOperationResult operation, string errorMessage = null)
        {
            Operation = operation;
            ErrorMessage = errorMessage ?? (operation?.Succeeded == true ? null : operation?.Message);
        }
    }
}

namespace HfsChargesContainer.Domain.Exceptions
{
    public class SpreadsheetInvalidHeadingsException : Exception
    {
        public SpreadsheetInvalidHeadingsException(string message) : base(message) { }
    }
}

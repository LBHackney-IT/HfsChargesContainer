namespace HfsChargesContainer.Domain.Exceptions
{
    public class MissingSpreadsheetHeadingsException : Exception
    {
        public MissingSpreadsheetHeadingsException(string message) : base(message) { }
    }
}

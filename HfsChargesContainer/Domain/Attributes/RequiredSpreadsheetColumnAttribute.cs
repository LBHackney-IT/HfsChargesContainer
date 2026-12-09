namespace HfsChargesContainer.Domain.Attributes
{
    /// <summary>
    /// Marks a spreadsheet column that must be present in every tab.
    /// If it is missing, the whole run halts. All other columns are optional.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property)]
    public class RequiredSpreadsheetColumnAttribute : Attribute { }
}

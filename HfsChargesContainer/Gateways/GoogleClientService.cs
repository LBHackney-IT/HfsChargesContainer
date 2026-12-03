using System.Dynamic;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Google.Apis.Sheets.v4;
using Google.Apis.Sheets.v4.Data;
using HfsChargesContainer.Domain.Attributes;
using HfsChargesContainer.Domain.Exceptions;
using HfsChargesContainer.Gateways.Interfaces;
using HfsChargesContainer.Helpers;
using Newtonsoft.Json;

namespace HfsChargesContainer.Gateways
{
    public class GoogleClientService : IGoogleClientService
    {
        private readonly SheetsService _sheetsService;

        public GoogleClientService(SheetsService sheetService)
        {
            _sheetsService = sheetService;
        }

        /// <summary>
        /// Makes a heading comparable: removes zero-width characters, turns non-breaking spaces,
        /// tabs and line breaks into normal spaces, collapses repeated spaces and trims the ends.
        /// </summary>
        private static string NormaliseHeading(string heading)
        {
            if (string.IsNullOrEmpty(heading))
                return string.Empty;

            var sb = new StringBuilder(heading.Length);
            foreach (char c in heading)
            {
                if (char.GetUnicodeCategory(c) == UnicodeCategory.Format)
                    continue; // zero-width space/joiner, byte order mark, etc.

                sb.Append(char.IsWhiteSpace(c) ? ' ' : c);
            }

            return Regex.Replace(sb.ToString(), " {2,}", " ").Trim();
        }

        public async Task<IList<_TEntity>> ReadSheetToEntitiesAsync<_TEntity>(string spreadSheetId, string sheetName,
            string sheetRange) where _TEntity : class
        {
            SpreadsheetsResource.ValuesResource.GetRequest getter =
                _sheetsService.Spreadsheets.Values.Get(spreadSheetId, $"{sheetName}!{sheetRange}");

            ValueRange response = await getter.ExecuteAsync().ConfigureAwait(false);
            IList<IList<object>> values = response.Values;

            if (values == null || !values.Any())
            {
                LoggingHandler.LogInfo($"No data found. Spreadsheet id: {spreadSheetId}, sheet name: {sheetName}, sheet range: {sheetRange}");
                return null;
            }
            LoggingHandler.LogInfo($"['{sheetName}'] Rows {values.Count} found");

            // Get the headers (normalised so invisible characters and spacing don't hide a heading)
            IList<string> headers = values.First().Select(cell => NormaliseHeading(cell?.ToString())).ToList();
            IList<object> rowObjects = new List<object>();
            LoggingHandler.LogInfo($"['{sheetName}'] Writing row values to objects, {headers.Count} headers found");

            // Heading checks, driven by the attributes on _TEntity:
            // - [RequiredSpreadsheetColumn] headings missing: halt the run.
            // - Any other heading missing: warn and email, then load the tab without that column.
            var expectedColumns = typeof(_TEntity)
                .GetProperties()
                .Select(p => (
                    Name: p.GetCustomAttribute<JsonPropertyAttribute>()?.PropertyName,
                    Required: p.GetCustomAttribute<RequiredSpreadsheetColumnAttribute>() != null))
                .Where(c => !string.IsNullOrEmpty(c.Name))
                .Select(c => (Name: NormaliseHeading(c.Name), c.Required))
                .ToList();

            var headerSet = new HashSet<string>(headers, StringComparer.OrdinalIgnoreCase);

            var missingRequired = expectedColumns
                .Where(c => c.Required && !headerSet.Contains(c.Name))
                .Select(c => c.Name)
                .ToList();

            if (missingRequired.Count > 0)
            {
                var message = $"Spreadsheet '{sheetName}' is missing required column headings: " +
                              string.Join(", ", missingRequired.Select(h => $"'{h}'"));
                LoggingHandler.LogError(message);
                throw new MissingSpreadsheetHeadingsException(message);
            }

            var missingOptional = expectedColumns
                .Where(c => !c.Required && !headerSet.Contains(c.Name))
                .Select(c => c.Name)
                .ToList();

            if (missingOptional.Count > 0)
            {
                var message = $"['{sheetName}'] Columns not found, loading the tab without them: " +
                              string.Join(", ", missingOptional.Select(h => $"'{h}'"));
                LoggingHandler.LogWarning(message);
                await EmailAlertsHandler.TrySendWarningAlert(
                    $"[Warning] Charges Ingest: missing columns in '{sheetName}'", message).ConfigureAwait(false);
            }

            // For each row of actual data
            foreach (var row in values.Skip(1))
            {
                int cellIterator = 0;
                int rowCellCount = row.Count;
                dynamic rowItem = new ExpandoObject();
                var rowItemAccessor = rowItem as IDictionary<string, object>;

                // Add the cell values using the headers as properties
                foreach (string header in headers)
                {
                    if (cellIterator < rowCellCount)
                    {
                        string propertyName = string.IsNullOrWhiteSpace(header)
                            ? $"Header{cellIterator}"
                            : header;

                        // Assign the value to this property
                        var cellValue = row[cellIterator++];
                        if (cellValue is string stringValue)
                        {
                            cellValue = stringValue.Trim();
                        }
                        rowItemAccessor[propertyName] = cellValue;
                    }
                }
                rowObjects.Add(rowItem);
            }


            try
            {
                LoggingHandler.LogInfo($"['{sheetName}'] Writing values to objects and serializing");
                var entities = new List<_TEntity>();
                bool hasErrors = false;

                for (int i = 0; i < rowObjects.Count; i++)
                {
                    try
                    {
                        string convertedJson = JsonConvert.SerializeObject(rowObjects[i]);
                        var entity = JsonConvert.DeserializeObject<_TEntity>(convertedJson);
                        if (entity != null)
                        {
                            entities.Add(entity);
                        }
                    }
                    catch (Exception exc)
                    {
                        hasErrors = true;
                        int spreadsheetRowNumber = i + 2; // exclude header
                        LoggingHandler.LogWarning($"['{sheetName}'] Skip row: Failure parsing row {spreadsheetRowNumber}. Message: {exc.Message}");
                    }
                }

                if (hasErrors)
                {
                    LoggingHandler.LogError($"['{sheetName}'] ALARM: Spreadsheet row parsing failed. Some rows were skipped.");
                }

                return entities;
            }
            catch (Exception exc)
            {
                LoggingHandler.LogInfo($"['{sheetName}'] Failure writing values to objects and serializing");
                LoggingHandler.LogInfo(exc.ToString());

                throw;
            }
        }
    }
}

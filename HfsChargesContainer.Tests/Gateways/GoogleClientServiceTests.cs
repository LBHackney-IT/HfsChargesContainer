using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Google.Apis.Http;
using Google.Apis.Services;
using Google.Apis.Sheets.v4;
using Google.Apis.Sheets.v4.Data;
using HfsChargesContainer.Domain.Attributes;
using HfsChargesContainer.Domain.Exceptions;
using HfsChargesContainer.Gateways;
using Moq;
using Moq.Protected;
using Newtonsoft.Json;
using Xunit;

namespace HfsChargesContainer.Tests.Gateways
{
    public class GoogleClientServiceTests
    {
        [Fact]
        public async Task ReadSheetToEntitiesAsyncShouldTrimSpacesAndSkipMalformedRows()
        {
            // Arrange
            var spreadSheetId = "1234";
            var sheetName = "Sheet1";
            var range = "A1:B2";

            IList<IList<object>> values = new List<IList<object>>
            {
                new List<object> { "Prop1", "Prop2" },
                new List<object> { "  Value 1  ", "100" },
                new List<object> { "Bad Row", "NotANumber" },
                new List<object> { "Value 3", "200" }
            };

            var serviceUnderTest = BuildGoogleClientService(values);

            // Act
            var results = await serviceUnderTest
                .ReadSheetToEntitiesAsync<TestSheetEntity>(spreadSheetId, sheetName, range)
                .ConfigureAwait(false);

            // Assert
            results.Should().NotBeNull();
            results.Should().HaveCount(2);
            results[0].Prop1.Should().Be("Value 1");
            results[0].Prop2.Should().Be(100);
            results[1].Prop1.Should().Be("Value 3");
            results[1].Prop2.Should().Be(200);
        }

        [Fact]
        public async Task ReadSheetToEntitiesAsyncShouldThrowWhenARequiredHeadingIsMissing()
        {
            // Arrange - 'Prop2' heading has been renamed, simulating the incident
            var spreadSheetId = "1234";
            var sheetName = "Sheet1";
            var range = "A1:B2";

            IList<IList<object>> values = new List<IList<object>>
            {
                new List<object> { "Prop1", "RenamedProp2" },
                new List<object> { "Value 1", "100" }
            };

            var serviceUnderTest = BuildGoogleClientService(values);

            // Act + Assert
            var exception = await Assert.ThrowsAsync<MissingSpreadsheetHeadingsException>(
                () => serviceUnderTest.ReadSheetToEntitiesAsync<TestSheetEntityWithRequiredHeadings>(spreadSheetId, sheetName, range)
            );

            exception.Message.Should().Contain("'Prop2'");
            exception.Message.Should().Contain(sheetName);
        }

        [Fact]
        public async Task ReadSheetToEntitiesAsyncShouldNotThrowWhenAllRequiredHeadingsArePresent()
        {
            // Arrange - both required headings are present, plus an extra column the code doesn't map
            var spreadSheetId = "1234";
            var sheetName = "Sheet1";
            var range = "A1:C2";

            IList<IList<object>> values = new List<IList<object>>
            {
                new List<object> { "Prop1", "Prop2", "ExtraColumn" },
                new List<object> { "Value 1", "100", "ignored" }
            };

            var serviceUnderTest = BuildGoogleClientService(values);

            // Act + Assert - no exception should be thrown
            var results = await serviceUnderTest
                .ReadSheetToEntitiesAsync<TestSheetEntityWithRequiredHeadings>(spreadSheetId, sheetName, range)
                .ConfigureAwait(false);

            results.Should().HaveCount(1);
        }

        private static GoogleClientService BuildGoogleClientService(IList<IList<object>> values)
        {
            var jsonResponse = JsonConvert.SerializeObject(new ValueRange { Values = values });

            var mockHandler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
            mockHandler
                .Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.IsAny<HttpRequestMessage>(),
                    ItExpr.IsAny<CancellationToken>()
                )
                .ReturnsAsync(new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    Content = new StringContent(jsonResponse)
                });

            var mockHttpClientFactory = new Mock<IHttpClientFactory>();
            mockHttpClientFactory.Setup(f => f.CreateHttpClient(It.IsAny<CreateHttpClientArgs>()))
                .Returns(new ConfigurableHttpClient(new ConfigurableMessageHandler(mockHandler.Object)));

            var initializer = new BaseClientService.Initializer
            {
                HttpClientFactory = mockHttpClientFactory.Object,
                ApplicationName = "Test"
            };

            return new GoogleClientService(new SheetsService(initializer));
        }

        // No [JsonProperty] attributes, heading check is skipped for this type
        public class TestSheetEntity
        {
            public string Prop1 { get; set; }
            public int Prop2 { get; set; }
        }

        // Both headings are [RequiredSpreadsheetColumn] : a missing one should halt the run
        public class TestSheetEntityWithRequiredHeadings
        {
            [RequiredSpreadsheetColumn]
            [JsonProperty("Prop1")]
            public string Prop1 { get; set; }

            [RequiredSpreadsheetColumn]
            [JsonProperty("Prop2")]
            public int Prop2 { get; set; }
        }

        // One required heading and one standard heading: a missing standard heading throws a warning and loads the sheet without it
        public class TestSheetEntityWithOptionalHeading
        {
            [RequiredSpreadsheetColumn]
            [JsonProperty("Prop1")]
            public string Prop1 { get; set; }

            [JsonProperty("OptionalProp")]
            public decimal? OptionalProp { get; set; }
        }

        [Fact]
        public async Task ReadSheetToEntitiesAsyncShouldLoadWithoutANonRequiredHeadingThatIsAbsent()
        {
            // Arrange - only the required heading is present; the other is absent
            var spreadSheetId = "1234";
            var sheetName = "Sheet1";
            var range = "A1:A2";

            IList<IList<object>> values = new List<IList<object>>
            {
                new List<object> { "Prop1" },
                new List<object> { "Value 1" }
            };

            var serviceUnderTest = BuildGoogleClientService(values);

            // Act + Assert - no exception should be thrown even though OptionalProp is absent
            var results = await serviceUnderTest
                .ReadSheetToEntitiesAsync<TestSheetEntityWithOptionalHeading>(spreadSheetId, sheetName, range)
                .ConfigureAwait(false);

            results.Should().HaveCount(1);
            results[0].Prop1.Should().Be("Value 1");
            results[0].OptionalProp.Should().BeNull();
        }

        [Fact]
        public async Task ReadSheetToEntitiesAsyncShouldMatchHeadingsWithInvisibleCharactersAndSpacing()
        {
            // Arrange - trailing space, zero-width space, non-breaking space and a double space in the headings
            IList<IList<object>> values = new List<IList<object>>
            {
                new List<object> { "Prop1 ", "Prop\u200B2\u00A0" },
                new List<object> { "Value 1", "100" }
            };

            var serviceUnderTest = BuildGoogleClientService(values);

            // Act
            var results = await serviceUnderTest
                .ReadSheetToEntitiesAsync<TestSheetEntityWithRequiredHeadings>("1234", "Sheet1", "A:B")
                .ConfigureAwait(false);

            // Assert - both required headings are matched, so no exception and the values map
            results.Should().HaveCount(1);
            results[0].Prop1.Should().Be("Value 1");
            results[0].Prop2.Should().Be(100);
        }

        [Fact]
        public async Task ReadSheetToEntitiesAsyncShouldMatchHeadingsIgnoringCase()
        {
            // Arrange - headings differ from the expected names only by case
            IList<IList<object>> values = new List<IList<object>>
            {
                new List<object> { "PROP1", "prop2" },
                new List<object> { "Value 1", "100" }
            };

            var serviceUnderTest = BuildGoogleClientService(values);

            // Act
            var results = await serviceUnderTest
                .ReadSheetToEntitiesAsync<TestSheetEntityWithRequiredHeadings>("1234", "Sheet1", "A:B")
                .ConfigureAwait(false);

            // Assert
            results.Should().HaveCount(1);
            results[0].Prop1.Should().Be("Value 1");
            results[0].Prop2.Should().Be(100);
        }
    }
}

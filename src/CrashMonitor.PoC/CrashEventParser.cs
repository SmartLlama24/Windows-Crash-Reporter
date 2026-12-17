using System.Globalization;
using System.Xml.Linq;

namespace CrashMonitor.PoC;

public static class CrashEventParser
{
    public static ObservedCrashEvent Parse(
        string providerName,
        int eventId,
        DateTimeOffset timestamp,
        string rawXml,
        string? renderedMessage = null)
    {
        var root = XDocument.Parse(rawXml).Root;
        XNamespace ns = "http://schemas.microsoft.com/win/2004/08/events/event";
        var data = root?.Element(ns + "EventData")?.Elements(ns + "Data").ToArray() ?? [];
        var version = (string?)root?.Element(ns + "System")?.Element(ns + "Version");
        var isApplicationError = providerName.Equals("Application Error", StringComparison.OrdinalIgnoreCase) && eventId == 1000;
        var isWer = providerName.Equals("Windows Error Reporting", StringComparison.OrdinalIgnoreCase) && eventId == 1001;
        var legacyLayout = version == "0" && data.All(item => item.Attribute("Name") is null) &&
            ((isApplicationError && data.Length == 15) || (isWer && data.Length == 23));

        string? Field(int index, params string[] names)
        {
            var named = data.FirstOrDefault(item =>
                names.Any(name => string.Equals((string?)item.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase)));
            var value = named?.Value ?? (legacyLayout ? data[index].Value : null);
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        int? processId = null;
        string? processName = null;
        string? reportId = null;
        string? eventName = null;
        string? exceptionCode = null;
        string? exceptionInformation = null;
        string? applicationPath = null;
        string? faultingModule = null;
        string[]? attachedFiles = null;
        string? reportPath = null;
        DateTimeOffset? processCreationTime = null;

        if (isApplicationError)
        {
            processName = Field(0, "AppName", "ApplicationName");
            faultingModule = Field(3, "ModuleName", "FaultingModuleName");
            exceptionCode = Field(6, "ExceptionCode");
            var pidText = Field(8, "ProcessId", "FaultingProcessId");
            if (pidText is not null)
            {
                var hex = pidText.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? pidText[2..] : pidText;
                if (int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var pid) && pid > 0)
                {
                    processId = pid;
                }
            }

            applicationPath = Field(10, "AppPath", "ApplicationPath");
            reportId = Field(12, "ReportId", "IntegratorReportId");
            var creationTime = Field(9, "ProcessCreationTime");
            if (creationTime is not null)
            {
                var hex = creationTime.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? creationTime[2..] : creationTime;
                if (long.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var fileTime) && fileTime > 0)
                {
                    try
                    {
                        processCreationTime = DateTimeOffset.FromFileTime(fileTime);
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        // Invalid external FILETIME is not usable as process identity.
                    }
                }
            }
        }
        else if (isWer)
        {
            eventName = Field(2, "EventName");
            processName = Field(5, "P1", "ApplicationName");
            if (string.Equals(eventName, "CLR20r3", StringComparison.OrdinalIgnoreCase))
            {
                exceptionInformation = Field(13, "P9", "ExceptionInformation");
            }

            var files = Field(15, "AttachedFiles");
            attachedFiles = files?.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            reportPath = Field(16, "StorePath", "ReportPath");
            reportId = Field(19, "ReportId");
        }

        return new ObservedCrashEvent(
            providerName, eventId, timestamp, processId, processName, renderedMessage, rawXml,
            Guid.TryParse(reportId, out var parsedReportId) ? parsedReportId : null,
            eventName, exceptionCode, exceptionInformation, applicationPath, faultingModule,
            attachedFiles, reportPath, processCreationTime);
    }
}

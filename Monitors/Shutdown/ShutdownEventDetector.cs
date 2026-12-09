
using System.Diagnostics.Eventing.Reader;
using System.Xml.Linq;

namespace LabMonitorAgent;

public class ShutdownEventDetector
{
    private readonly ILogger<ShutdownEventDetector> logger;

    public ShutdownEventDetector(
        ILogger<ShutdownEventDetector> logger
    )
    {
        this.logger = logger;
    }

    public string? DetectShutdownType(DateTime notificationTime)
    {
        try
        {
            EventLogQuery query = new(
                "System",
                PathType.LogName,
                "*[System[Provider[@Name='User32'] and EventID=1074]]"
            )
            {
                ReverseDirection = true
            };

            using EventLogReader reader = new(query);

            for (int i = 0; i < 10; i++)
            {
                using EventRecord? record = reader.ReadEvent();

                if (record == null)
                {
                    break;
                }

                if (record.TimeCreated == null)
                {
                    continue;
                }

                DateTime eventTime = record.TimeCreated.Value;
                TimeSpan difference = notificationTime - eventTime;

                if (
                    difference < TimeSpan.FromSeconds(-5) ||
                    difference > TimeSpan.FromMinutes(2)
                )
                {
                    continue;
                }

                XDocument document = XDocument.Parse(record.ToXml());

                string? shutdownType = document
                    .Descendants()
                    .FirstOrDefault(element =>
                        element.Name.LocalName == "Data" &&
                        (string?)element.Attribute("Name") == "param5"
                    )
                    ?.Value;

                switch (shutdownType?.Trim().ToLowerInvariant())
                {
                    case "power off":
                        logger.LogInformation(
                            "Detected normal Windows shutdown."
                        );
                        return "SYSTEM_SHUTDOWN";

                    case "restart":
                        logger.LogInformation(
                            "Detected Windows restart."
                        );
                        return "SYSTEM_RESTART";
                }
            }

            logger.LogWarning(
                "No matching Windows shutdown event was found."
            );

            return null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Could not detect the Windows shutdown type."
            );

            return null;
        }
    }
}

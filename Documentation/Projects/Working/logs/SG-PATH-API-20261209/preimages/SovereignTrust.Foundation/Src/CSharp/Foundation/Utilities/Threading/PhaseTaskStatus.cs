using System;
namespace SovereignTrust.Foundation.Utilities.Threading;
public class PhaseTaskStatus
{
    public string TaskId { get; set; }
    public string TaskName { get; set; }
    public string OwnerId { get; set; }
    public string State { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? StartedUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
}

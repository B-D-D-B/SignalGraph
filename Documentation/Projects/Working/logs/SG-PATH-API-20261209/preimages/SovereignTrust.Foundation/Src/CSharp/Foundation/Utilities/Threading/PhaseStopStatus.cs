namespace SovereignTrust.Foundation.Utilities.Threading;
public sealed class PhaseStopStatus : PhaseTaskStatus
{
    public string PriorState { get; set; }
    public bool StopRequested { get; set; }
    public bool StopCompleted { get; set; }
    public bool? RunspaceClosed { get; set; }
    public bool AlreadyTerminal { get; set; }
}

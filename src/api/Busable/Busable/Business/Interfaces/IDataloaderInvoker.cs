namespace Busable.Business.Interfaces
{
    /// <summary>
    /// Starts the dataloader for one agency load and returns without waiting for it to finish.
    /// </summary>
    /// <remarks>
    /// The API Lambda times out at 30 seconds and a load can take up to 15 minutes, so the dataloader runs on its own
    /// and reports progress in load_runs. Throws if the dataloader could not be started.
    /// </remarks>
    public interface IDataloaderInvoker
    {
        Task StartAgencyLoadAsync(string agency, string loadId, CancellationToken cancellationToken = default);
    }
}

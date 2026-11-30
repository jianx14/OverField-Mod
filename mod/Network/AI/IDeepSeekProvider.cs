using DeepSeekClientMod;

namespace mod.Network.AI
{
    // Default-ALC contract: no Logic types or transport resources cross this boundary.
    public interface IDeepSeekProvider : IDisposable
    {
        bool IsInitialized { get; }
        string LastError { get; }
        Task<string> ChatAsync(string message, CancellationToken cancellationToken);
        Task ManualCompressAsync(int keepCount);
        void ClearHistory();
        void SetSystemMessage(string content);
        IReadOnlyList<Message> GetHistory();
        void RestoreHistory(IReadOnlyList<Message> history);
        void SaveHistory(string filePath);
        void LoadHistory(string filePath);
    }
}

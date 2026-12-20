using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SCTool_Redesigned.Update
{
    public interface IUpdateRepository : IDisposable
    {
        string Name { get; }
        string Repository { get; }
        UpdateRepositoryType Type { get; }
        string? CurrentVersion { get; }
        bool AllowPreReleases { get; set; }

        void SetCurrentVersion(string version);
        Task<List<UpdateInfo>> GetAllAsync(CancellationToken cancellationToken);
        Task<string> DownloadAsync(UpdateInfo updateInfo, string downloadPath, CancellationToken cancellationToken, IDownloadProgress? downloadProgress);
    }
}

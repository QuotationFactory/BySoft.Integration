using System.Threading;
using System.Threading.Tasks;
using QF.BySoft.Manufacturability.Models;

namespace QF.BySoft.Manufacturability.Interfaces;

public interface IBySoftApi
{
    Task<string?> GetUriFromPartNameAsync(string partName, string subDirectory, bool includeSubfolders, CancellationToken cancellationToken);
    Task<PartInfo> GetPartInfoAsync(string partUri, CancellationToken cancellationToken);
    Task ImportPartAsync(string path, string subDirectory, CancellationToken cancellationToken);
    Task UpdatePartAsync(string partUri, UpdatePartArgs updatePartArgs, CancellationToken cancellationToken);
    Task<SetTechnologyResponse?> SetBendingTechnologyAsync(string partUri, CancellationToken cancellationToken);
    Task<SetTechnologyResponse?> SetCuttingTechnologyAsync(string partUri, CancellationToken cancellationToken);
    Task<CheckPartResponse> CheckPartAsync(string partUri, CancellationToken cancellationToken);
    Task DeletePartAsync(string partUri, CancellationToken cancellationToken);
}

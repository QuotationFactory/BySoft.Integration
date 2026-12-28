using QF.BySoft.Entities.Repositories;

namespace QF.BySoft.LocalData;

public class ResourceMappingRepository(ExcelWorkbookReader workbooks) : IResourceMappingRepository
{
    public string GetBySoftMachineName(string resourceId)
    {
        return workbooks.Find("MachineMapping.xlsx", resourceId);
    }
}

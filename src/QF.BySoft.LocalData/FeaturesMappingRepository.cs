using QF.BySoft.Entities.Repositories;

namespace QF.BySoft.LocalData;

public class FeaturesMappingRepository(ExcelWorkbookReader workbooks) : IFeaturesMappingRepository
{
    public string GetCustomFeatureDescription(string featureName)
    {
        return workbooks.Find("FeaturesMapping.xlsx", featureName);
    }
}

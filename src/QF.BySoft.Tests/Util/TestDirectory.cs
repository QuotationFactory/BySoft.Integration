using System.IO;

namespace QF.BySoft.Tests.Util;

public static class TestDirectory
{
    public static string Create() => Directory.CreateTempSubdirectory("qf-bysoft-").FullName;
}

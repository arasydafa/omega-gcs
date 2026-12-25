using System.IO;
using System.Runtime.CompilerServices;
using Gcs.Core.Storage;

namespace Gcs.UiTests;

/// <summary>
/// Keeps these tests (and the app they launch) out of the real station data folder. It
/// runs before any test, because the data root is resolved once per process.
/// </summary>
internal static class TestDataRoot
{
    [ModuleInitializer]
    internal static void Redirect()
        => Environment.SetEnvironmentVariable(
            GcsDataPaths.OverrideEnvironmentVariable,
            Directory.CreateTempSubdirectory("omega-ui-tests-").FullName);
}

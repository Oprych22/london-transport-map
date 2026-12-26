namespace Transport.Core.Tests;

static class Fixture
{
    public static Stream Open(string path) => File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", path));
}

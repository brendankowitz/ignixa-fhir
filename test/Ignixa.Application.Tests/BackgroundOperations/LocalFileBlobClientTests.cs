using System.Text;
using Ignixa.DataLayer.BlobStorage.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;

namespace Ignixa.Application.Tests.BackgroundOperations;

public sealed class LocalFileBlobClientTests : IDisposable
{
    private readonly string _parent = Path.Combine("local-blob-client-tests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(false, "")]
    [InlineData(false, "/")]
    [InlineData(true, "")]
    [InlineData(true, "/")]
    public async Task GivenRootDirectory_WhenBlobWritten_ThenItIsReadListedAndDeletedUnderTheRoot(bool absolute, string suffix)
    {
        // Arrange
        string root = Path.Combine(_parent, "exports");
        LocalFileBlobClient client = CreateClient((absolute ? Path.GetFullPath(root) : root) + suffix);

        // Act
        await client.WriteBlobAsync("run1/Patient.ndjson", Content("{}"), CancellationToken.None);

        // Assert
        File.Exists(Path.Combine(root, "run1", "Patient.ndjson")).ShouldBeTrue();
        using (var reader = new StreamReader(await client.ReadBlobAsync("run1/Patient.ndjson", CancellationToken.None)))
        {
            (await reader.ReadToEndAsync()).ShouldBe("{}");
        }

        (await client.ListBlobsAsync("run1/", CancellationToken.None)).ShouldBe(["run1/Patient.ndjson"]);
        await client.DeleteBlobAsync("run1/Patient.ndjson", CancellationToken.None);
        (await client.BlobExistsAsync("run1/Patient.ndjson", CancellationToken.None)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false, "../exports-private/secret.ndjson")]
    [InlineData(true, "../exports-private/secret.ndjson")]
    [InlineData(false, "../secret.ndjson")]
    [InlineData(true, "run1/../../secret.ndjson")]
    public async Task GivenPathOutsideTheRoot_WhenRead_ThenItIsRefused(bool absolute, string path)
    {
        // Arrange
        string root = Path.Combine(_parent, "exports");
        LocalFileBlobClient client = CreateClient(absolute ? Path.GetFullPath(root) : root);
        string target = Path.GetFullPath(Path.Combine(root, path));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllTextAsync(target, "secret");

        // Act
        Func<Task> read = async () => (await client.ReadBlobAsync(path, CancellationToken.None)).Dispose();

        // Assert
        (await read.ShouldThrowAsync<InvalidOperationException>()).Message.ShouldContain("Path traversal detected");
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("run1/..")]
    public async Task GivenPrefixNamingTheRoot_WhenListed_ThenOnlyBlobsInTheRootAreReturned(string prefix)
    {
        // Arrange
        string root = Path.Combine(_parent, "exports");
        LocalFileBlobClient client = CreateClient(root);
        await client.WriteBlobAsync("run1/Patient.ndjson", Content("{}"), CancellationToken.None);
        string sibling = Path.Combine(_parent, "sibling");
        Directory.CreateDirectory(sibling);
        await File.WriteAllTextAsync(Path.Combine(sibling, "exports"), "outside");

        // Act
        List<string> blobs = await client.ListBlobsAsync(prefix, CancellationToken.None);

        // Assert
        blobs.ShouldBe(["run1/Patient.ndjson"]);
    }

    public void Dispose()
    {
        if (Directory.Exists(_parent))
        {
            Directory.Delete(_parent, recursive: true);
        }
    }

    private static LocalFileBlobClient CreateClient(string root) =>
        new(Options.Create(new LocalFileBlobStorageOptions { RootDirectory = root }), NullLogger<LocalFileBlobClient>.Instance);

    private static MemoryStream Content(string text) => new(Encoding.UTF8.GetBytes(text));
}

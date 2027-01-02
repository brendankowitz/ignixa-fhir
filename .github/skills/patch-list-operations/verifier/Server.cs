using System.Text;
using System.Text.Json.Nodes;
using Ignixa.Abstractions;
using Ignixa.Application.Features.Patch;
using Ignixa.Application.Features.Patch.Executors;
using Ignixa.Application.Features.Patch.Validation;
using Ignixa.Application.Features.Resource;
using Ignixa.Application.Features.Search;
using Ignixa.Application.Infrastructure;
using Ignixa.Application.Infrastructure.Behaviors;
using Ignixa.Domain.Abstractions;
using Ignixa.Domain.Models;
using Ignixa.FhirMappingLanguage.Mutator;
using Ignixa.FhirPath.Evaluation;
using Ignixa.FhirPath.Parser;
using Ignixa.Search.Definition;
using Ignixa.Serialization;
using Ignixa.Validation;
using Ignixa.Validation.Schema;
using Ignixa.Validation.Services;
using Medino;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Ignixa.PatchListOperationsVerifier;

/// <summary>
/// The real PatchResourceHandler, built as ApplicationServicesRegistration.RegisterPatchServices builds it, and the real
/// ValidationBehavior on the save that it sends. Only the repository, the mediator and the final write are replaced.
/// </summary>
internal sealed class Server
{
    private readonly FhirVersion _version;
    private readonly FhirRequestContextAccessor _accessor = new();
    private readonly PatchResourceHandler _handler;
    private ReadOnlyMemory<byte> _stored;
    private string? _saved;

    internal Server(FhirVersion version)
    {
        _version = version;
        var versions = new FhirVersionContext(NullLoggerFactory.Instance, new SearchParameterResolutionOptions(), NullFhirBaseUriProvider.Instance);
        var schema = versions.GetSchemaProvider(version, 1);
        var terminology = new InMemoryTerminologyService(schema.ValueSetProvider);
        var schemas = new ProfileAwareValidationSchemaResolver(new CachedValidationSchemaResolver(
            new StructureDefinitionSchemaResolver(schema, new StructureDefinitionSchemaBuilder(), terminology)));
        var validation = new ValidationBehavior(
            _accessor, versions, (_, _) => schemas, terminology, NullLogger<ValidationBehavior>.Instance);

        var repository = Substitute.For<IFhirRepository>();
        repository.GetAsync(Arg.Any<ResourceKey>(), Arg.Any<CancellationToken>()).Returns(_ =>
            new ValueTask<SearchEntryResult?>(new SearchEntryResult("Patient", "p1", "1", DateTimeOffset.UnixEpoch, _stored)));
        var repositories = Substitute.For<IFhirRepositoryFactory>();
        repositories.GetRepositoryAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).ReturnsForAnyArgs(repository);

        var mediator = Substitute.For<IMediator>();
        mediator.SendAsync(Arg.Any<IRequest<UpdateResult>>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var save = (CreateOrUpdateResourceCommand)call.Arg<IRequest<UpdateResult>>();
            return validation.HandleAsync(save, () => Write(save), CancellationToken.None);
        });

        var mutator = new JsonNodeMutator(new FhirPathEvaluator(), new FhirPathParser(), () => schema);
        var add = new AddOperationExecutor(NullLogger<AddOperationExecutor>.Instance, mutator);
        var delete = new DeleteOperationExecutor(NullLogger<DeleteOperationExecutor>.Instance, mutator);
        _handler = new PatchResourceHandler(
            repositories,
            new FhirPatchParametersParser(),
            new FhirPatchEngine(NullLogger<FhirPatchEngine>.Instance,
            [
                add,
                new InsertOperationExecutor(NullLogger<InsertOperationExecutor>.Instance, mutator),
                delete,
                new ReplaceOperationExecutor(NullLogger<ReplaceOperationExecutor>.Instance, mutator),
                new MoveOperationExecutor(NullLogger<MoveOperationExecutor>.Instance, delete, add, mutator),
            ]),
            new FhirPatchValidator(),
            new ImmutablePropertyValidator(),
            NullLogger<PatchResourceHandler>.Instance,
            mediator,
            _accessor,
            versions);
    }

    /// <summary>Applies the operations as one PATCH. Gives the resource handed to the write, or the refusal.</summary>
    internal async Task<(JsonObject? Saved, Exception? Refusal)> PatchAsync(JsonObject patient, IEnumerable<JsonObject> operations)
    {
        _stored = Encoding.UTF8.GetBytes(patient.ToJsonString());
        _saved = null;
        _accessor.RequestContext = new FhirRequestContext
        {
            TenantId = 1,
            FhirVersion = _version,
            TenantConfiguration = new TenantConfiguration
            {
                TenantId = 1,
                DisplayName = "Verifier",
                FhirVersion = _version == FhirVersion.R5 ? "5.0" : "4.0"
            }
        };
        var document = new JsonObject
        {
            ["resourceType"] = "Parameters",
            ["parameter"] = new JsonArray([.. operations])
        };

        Exception? refusal = null;
        try
        {
            await _handler.HandleAsync(
                new PatchResourceCommand(1, "Patient", "p1", JsonSourceNodeFactory.Parse(document.ToJsonString())!),
                CancellationToken.None);
        }
#pragma warning disable CA1031 // The kind of the exception is judged by the caller.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            refusal = exception;
        }

        return (_saved == null ? null : (JsonObject)JsonNode.Parse(_saved)!, refusal);
    }

    private Task<UpdateResult> Write(CreateOrUpdateResourceCommand save)
    {
        _saved = save.JsonNode.SerializeToString();
        return Task.FromResult(new UpdateResult(
            new ResourceKey("Patient", "p1", "2"), Encoding.UTF8.GetBytes(_saved), DateTimeOffset.UnixEpoch));
    }
}

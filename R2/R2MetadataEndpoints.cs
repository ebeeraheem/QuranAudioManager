using Microsoft.Extensions.Options;
using QuranAudioManager.Configuration;

namespace QuranAudioManager.R2;

public static class R2MetadataEndpoints
{
    public static IEndpointRouteBuilder MapR2MetadataEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/r2/metadata")
            .WithTags("R2 Metadata");

        group.MapPost("/reciters", async (
            R2RecitersMetadataService service,
            IOptions<R2Options> r2Options,
            ILogger<R2MetadataEndpointLogCategory> logger,
            CancellationToken cancellationToken) =>
        {
            if (!IsR2Configured(r2Options.Value))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["R2"] = ["BucketName, AccountId, AccessKeyId, and SecretAccessKey must be configured before reciters metadata can be updated."]
                });
            }

            try
            {
                var result = await service.UpdateAsync(cancellationToken);
                return Results.Ok(result);
            }
            catch (InvalidDataException exception)
            {
                logger.LogWarning(exception, "R2 reciters metadata update rejected because the remote metadata is invalid.");
                return Results.Problem(
                    title: "Invalid R2 reciters metadata",
                    detail: exception.Message,
                    statusCode: StatusCodes.Status422UnprocessableEntity);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "R2 reciters metadata update failed.");
                return Results.Problem(
                    title: "R2 reciters metadata update failed",
                    detail: exception.Message,
                    statusCode: StatusCodes.Status502BadGateway);
            }
        })
        .WithName("UpdateR2RecitersMetadata")
        .WithSummary("Updates the root reciters.json from complete live R2 recitations.")
        .WithDescription("Backs up the current root reciters.json locally, appends complete live R2 reciters that are not already present, updates the timestamp, and uploads it back to R2.");

        return endpoints;
    }

    private static bool IsR2Configured(R2Options options)
    {
        return !string.IsNullOrWhiteSpace(options.BucketName) &&
            !string.IsNullOrWhiteSpace(options.AccountId) &&
            options.HasCredentials;
    }
}

public sealed class R2MetadataEndpointLogCategory;

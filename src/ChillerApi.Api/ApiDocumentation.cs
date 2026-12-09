using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.OpenApi;

namespace ChillerApi.Api;

internal static class ApiDocumentation
{
    private const string SecurityName = "bearer";
    private const string ReadingExample = """
        {
          "deviceId": "CH_01",
          "observedAt": "2025-01-01T00:15:00Z",
          "schemaVersion": 1,
          "values": {
            "chilledInC": 11.82, "chilledOutC": 8.77,
            "chilledPressureBar": 5.44, "loadPressureBar": 4.76
          }
        }
        """;

    public static void AddChillerOpenApi(this IServiceCollection services)
    {
        services.AddOpenApi("v1", options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "Chiller predictive maintenance";
                document.Info.Description = "On-premises telemetry, model jobs, alerts and audited work orders.";
                document.AddComponent(SecurityName, new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT"
                });
                document.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(SecurityName, document)] = [] }];
                return Task.CompletedTask;
            });
            options.AddOperationTransformer((operation, context, _) =>
            {
                var metadata = context.Description.ActionDescriptor.EndpointMetadata;
                if (metadata.OfType<IAllowAnonymous>().Any())
                    operation.Security = [];
                var roles = metadata.OfType<AuthorizationPolicy>().SelectMany(a => a.Requirements)
                    .OfType<RolesAuthorizationRequirement>().SelectMany(r => r.AllowedRoles).Distinct().ToArray();
                if (roles.Length > 0)
                    operation.Description = (operation.Description is null ? "" : operation.Description + " ") +
                        $"Role gates include {string.Join(", ", roles)}. Resource scope applies.";

                if (context.Description.HttpMethod == "POST" && context.Description.RelativePath == "api/v1/telemetry" &&
                    operation.RequestBody?.Content?.TryGetValue("application/json", out var json) == true)
                {
                    json.Example = JsonNode.Parse(ReadingExample);
                }
                return Task.CompletedTask;
            });
        });
    }
}

using System.Security.Cryptography;
using System.Text.Json.Nodes;
using BeyondTrust.Lite.Auth;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Scalar.AspNetCore;

namespace BeyondTrust.Lite;

/// <summary>OpenAPI document and viewer. They only describe the endpoints; nothing here takes part in answering them.</summary>
public static class Docs
{
    public const string DocumentPath = "/_lite/openapi.json";
    public const string ViewerPath = "/_lite/docs";

    private const string TokenPath = LiteApp.BasePath + "/auth/connect/token";
    private const string Bearer = "Bearer";

    /// <summary>Clients of the default seed. They are fixed, so a custom seed never reaches the page.</summary>
    private static readonly string[] Profiles = ["provisioner", "operator", "readonly"];

    /// <summary>The serializer accepts their absence, so that the error is the one of the API.</summary>
    private static readonly Dictionary<Type, string[]> RequiredInRequests = new()
    {
        [typeof(CreateUserRequest)] = ["UserType", "UserName", "AccessPolicyID"],
        [typeof(CreateGroupRequest)] = ["GroupName", "GroupType"],
        [typeof(CreateSafeRequest)] = ["Name"],
        [typeof(AssignSafePermissionRequest)] = ["PrincipalType", "PrincipalID", "PermissionFlags"],
        [typeof(CreateFolderRequest)] = ["Name", "ParentId"],
        [typeof(CreateSecretRequest)] = ["Title"],
        [typeof(OwnerModel)] = [],
    };

    public static void AddLiteDocs(this IServiceCollection services) => services.AddOpenApi(options =>
    {
        options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_1;
        options.AddDocumentTransformer(DescribeDocument);
        options.AddOperationTransformer(DescribeOperation);
        options.AddSchemaTransformer(DescribeSchema);
    });

    public static void MapLiteDocs(this IEndpointRouteBuilder app)
    {
        app.MapOpenApi(DocumentPath);
        app.MapScalarApiReference(ViewerPath, (options, context) =>
        {
            // Besides the options below, the browser itself is told not to talk to any other host.
            var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
            context.Response.Headers.ContentSecurityPolicy =
                $"default-src 'none'; script-src 'self' 'nonce-{nonce}'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; " +
                "font-src 'self' data:; connect-src 'self'; worker-src 'self' blob:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";

            options.WithTitle("BeyondTrust Lite")
                   .WithOpenApiRoutePattern(DocumentPath)
                   .WithProxy("")
                   .DisableTelemetry()
                   .DisableAgent()
                   .DisableMcp()
                   .HideDeveloperTools()
                   .HideClientButton()
                   .DisableSelectedClientPersistence()
                   .AddPreferredSecuritySchemes(Profiles[0]);
            options.Nonce = nonce;

            foreach (var profile in Profiles)
            {
                options.AddClientCredentialsFlow(profile, flow => flow
                    .WithClientId($"lite-{profile}")
                    .WithClientSecret($"lite-secret-{profile}")
                    .WithCredentialsLocation(CredentialsLocation.Body));
            }
        });
    }

    /// <summary>Adds to the document what the handlers do not tell, as they only return <see cref="IResult"/>.</summary>
    public static RouteHandlerBuilder Describe<T>(this RouteHandlerBuilder route, string summary, int success, params int[] errors) =>
        route.Produces<T>(success).DescribeErrors(summary, errors);

    /// <summary>For a success without a body.</summary>
    public static RouteHandlerBuilder Describe(this RouteHandlerBuilder route, string summary, int success, params int[] errors) =>
        route.Produces(success).DescribeErrors(summary, errors);

    private static RouteHandlerBuilder DescribeErrors(this RouteHandlerBuilder route, string summary, int[] errors)
    {
        route.WithSummary(summary);
        foreach (var status in errors) route.Produces<string>(status);
        return route;
    }

    public static RouteHandlerBuilder WithBodyExample(this RouteHandlerBuilder route, string json) =>
        route.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            foreach (var media in operation.RequestBody?.Content?.Values.OfType<OpenApiMediaType>() ?? [])
                media.Example = JsonNode.Parse(json);
            return Task.CompletedTask;
        });

    /// <summary>
    /// The endpoint reads the form itself. Declaring it with <c>Accepts</c> would make routing answer 415 to other media
    /// types, instead of the 400 of the API.
    /// </summary>
    public static RouteHandlerBuilder WithTokenForm(this RouteHandlerBuilder route) =>
        route.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Content = new Dictionary<string, IOpenApiMediaType>
                {
                    ["application/x-www-form-urlencoded"] = new OpenApiMediaType
                    {
                        Schema = new OpenApiSchema
                        {
                            Type = JsonSchemaType.Object,
                            Required = new HashSet<string> { "grant_type", "client_id", "client_secret" },
                            Properties = new Dictionary<string, IOpenApiSchema>
                            {
                                ["grant_type"] = new OpenApiSchema { Type = JsonSchemaType.String, Enum = ["client_credentials"] },
                                ["client_id"] = new OpenApiSchema { Type = JsonSchemaType.String },
                                ["client_secret"] = new OpenApiSchema { Type = JsonSchemaType.String },
                            },
                        },
                        Example = new JsonObject
                        {
                            ["grant_type"] = "client_credentials",
                            ["client_id"] = $"lite-{Profiles[0]}",
                            ["client_secret"] = $"lite-secret-{Profiles[0]}",
                        },
                    },
                },
            };
            return Task.CompletedTask;
        });

    /// <summary>Query names are matched regardless of case; the API reference writes them in PascalCase.</summary>
    public static RouteHandlerBuilder WithPascalCaseQuery(this RouteHandlerBuilder route) =>
        route.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            foreach (var parameter in operation.Parameters?.OfType<OpenApiParameter>() ?? [])
                parameter.Name = char.ToUpperInvariant(parameter.Name![0]) + parameter.Name[1..];
            return Task.CompletedTask;
        });

    private static Task DescribeDocument(
        OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Info = new OpenApiInfo
        {
            Title = "BeyondTrust Lite",
            Version = "v3",
            Description =
                "Unofficial local simulator of the BeyondTrust Secrets Safe API, for development and CI only. Not affiliated with " +
                "BeyondTrust. Never enter a real credential or secret.\n\nErrors are JSON strings. A call that is not listed here " +
                "answers 501. The headers `X-Lite-Fault` (a status) and `X-Lite-Delay-Ms` make a single API call fail or wait.",
        };
        document.Servers = [new OpenApiServer { Url = "/" }]; // Same origin, whatever the port mapping.
        document.Tags = new HashSet<OpenApiTag>
        {
            new() { Name = "Auth", Description = "OAuth client credentials and session." },
            new() { Name = "Safes" },
            new() { Name = "Folders and secrets" },
            new() { Name = "Users" },
            new() { Name = "Groups" },
            new() { Name = "Lite admin", Description = "Only exists in the simulator, outside the base path of the API." },
        };

        // One scheme per profile, so that switching is choosing another one. The viewer fills in their credentials.
        foreach (var profile in Profiles)
        {
            document.AddComponent<IOpenApiSecurityScheme>(profile, new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Description = $"Client `lite-{profile}` of the default seed.",
                Flows = new OpenApiOAuthFlows
                {
                    ClientCredentials = new OpenApiOAuthFlow
                    {
                        TokenUrl = new Uri(TokenPath, UriKind.Relative),
                        Scopes = new Dictionary<string, string>(),
                    },
                },
            });
        }

        document.AddComponent<IOpenApiSecurityScheme>(Bearer, new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            Description = "A token issued by the token endpoint.",
        });
        return Task.CompletedTask;
    }

    private static Task DescribeOperation(
        OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        operation.Responses ??= [];
        if (operation.RequestBody is not null)
        {
            operation.Responses.TryAdd("400", Error("Bad Request"));
            operation.Responses.TryAdd("415", Error("Unsupported Media Type"));
        }

        if (context.Description.ActionDescriptor.EndpointMetadata.OfType<RequiresBearer>().Any())
        {
            operation.Responses.TryAdd("401", Error("Unauthorized"));
            operation.Security =
            [
                .. Profiles.Append(Bearer).Select(scheme =>
                    new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(scheme, context.Document)] = [] }),
            ];
        }

        return Task.CompletedTask;
    }

    private static OpenApiResponse Error(string description) => new()
    {
        Description = description,
        Content = new Dictionary<string, IOpenApiMediaType>
        {
            ["application/json"] = new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String } },
        },
    };

    private static Task DescribeSchema(
        OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        // Numbers are also accepted as strings, but never written like that.
        if (schema.Type is { } type && type.HasFlag(JsonSchemaType.Integer))
        {
            schema.Type = type & ~JsonSchemaType.String;
            schema.Pattern = null;
        }

        if (RequiredInRequests.TryGetValue(context.JsonTypeInfo.Type, out var required)) schema.Required = required.ToHashSet();
        return Task.CompletedTask;
    }
}

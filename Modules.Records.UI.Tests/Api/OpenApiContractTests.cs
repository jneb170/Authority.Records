using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Api;

/// <summary>
/// What every route under /api/v1 must tell a client in the OpenAPI document, so the TypeScript types generated from
/// the committed snapshot (<c>web/openapi/v1.json</c>) are usable: a handler that returns <c>IResult</c> has no
/// response schema unless its route declares one with <c>.Produces&lt;T&gt;()</c>, and the client's type is then
/// <c>never</c>.
/// </summary>
public sealed class OpenApiContractTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    [Fact]
    public async Task EveryOperation_DeclaresASuccessResponse_AndASchemaForAnyBody()
    {
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));
        var paths = (await JsonAsync(await client.GetAsync("/api/v1/openapi.json"))).GetProperty("paths");

        var missing = new List<string>();
        foreach (var path in paths.EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                var responses = operation.Value.GetProperty("responses").EnumerateObject().ToList();
                var successes = responses.Where(r => r.Name.StartsWith('2')).ToList();
                if (successes.Count == 0)
                    missing.Add($"{operation.Name.ToUpperInvariant()} {path.Name}: no success response");

                // A 200 or 201 carries a body; it needs its schema. A 204 has none.
                foreach (var success in successes.Where(r => r.Name is "200" or "201"))
                {
                    if (!success.Value.TryGetProperty("content", out var content) || !content.EnumerateObject().Any())
                        missing.Add($"{operation.Name.ToUpperInvariant()} {path.Name}: {success.Name} has no schema; add .Produces<T>() (or .Produces(204))");
                }
            }
        }

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }
}

using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using RelAte.Api.Services;
using Xunit;

namespace RelAte.Api.Tests;

public class LlmProvidersTests
{
    private class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public HttpRequestMessage? LastRequest { get; private set; }
        public string? LastRequestBody { get; private set; }

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            if (request.Content != null)
            {
                LastRequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }
            return _responder(request);
        }
    }

    [Fact]
    public async Task MockProvider_ReturnsExpectedJdAnd1536DimEmbedding()
    {
        var provider = new MockLlmProvider();
        var jd = await provider.ParseJobDescriptionAsync("Senior .NET role");
        var embedding = await provider.GenerateEmbeddingAsync("C# .NET Core");

        Assert.Equal("Senior .NET Backend Engineer", jd.RoleTitle);
        Assert.Contains("C#", jd.MandatorySkills);
        Assert.Equal(1536, embedding.Length);
    }

    [Fact]
    public async Task GeminiFlashProvider_ParsesEmbeddingAndForwardsSystemInstruction()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.Contains(":embedContent"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"embedding":{"values":[0.1,0.2,0.3]}}""", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"candidates":[{"content":{"parts":[{"text":"{\"role_title\":\"Backend Dev\",\"mandatory_skills\":[\"C#\"],\"optional_skills\":[],\"min_experience_years\":2}"}]}}]}""", Encoding.UTF8, "application/json")
            };
        });

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gemini:ApiKey"] = "test-key",
                ["Gemini:Model"] = "gemini-1.5-flash",
                ["Gemini:EmbeddingModel"] = "text-embedding-004"
            })
            .Build();

        var provider = new GeminiFlashProvider(new HttpClient(handler), config);

        var embedding = await provider.GenerateEmbeddingAsync("C# .NET");
        Assert.Equal(new[] { 0.1f, 0.2f, 0.3f }, embedding);

        var text = await provider.GenerateTextAsync("hello", systemInstruction: "be concise");
        Assert.Contains("Backend Dev", text);
        Assert.Contains("system_instruction", handler.LastRequestBody);
    }

    [Fact]
    public async Task AzureOpenAIProvider_ParsesChatAndEmbeddingResponses()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsoluteUri.Contains("/embeddings"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"data":[{"embedding":[0.5,-0.25]}]}""", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"content":"Azure response"}}]}""", Encoding.UTF8, "application/json")
            };
        });

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AzureOpenAI:Endpoint"] = "https://example.openai.azure.com",
                ["AzureOpenAI:ApiKey"] = "test-azure-key",
                ["AzureOpenAI:ChatDeployment"] = "gpt-4o-mini",
                ["AzureOpenAI:EmbeddingDeployment"] = "text-embedding-3-small"
            })
            .Build();

        var provider = new AzureOpenAIProvider(new HttpClient(handler), config);

        var embedding = await provider.GenerateEmbeddingAsync("C# .NET");
        Assert.Equal(new[] { 0.5f, -0.25f }, embedding);

        var text = await provider.GenerateTextAsync("hello", systemInstruction: "sys");
        Assert.Equal("Azure response", text);
    }
}

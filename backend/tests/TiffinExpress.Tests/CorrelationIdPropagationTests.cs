using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using OrderService.Middleware;

namespace TiffinExpress.Tests;

public class CorrelationIdPropagationTests
{
    private sealed class CapturingHandler : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    [Fact]
    public async Task DelegatingHandler_CopiesCorrelationIdToOutgoingHttpRequest()
    {
        var context = new DefaultHttpContext();
        context.Items[CorrelationIdMiddleware.HeaderName] = "req-hop-abc12345";
        var accessor = new HttpContextAccessor { HttpContext = context };

        var inner = new CapturingHandler();
        var handler = new CorrelationIdDelegatingHandler(accessor) { InnerHandler = inner };
        using var invoker = new HttpMessageInvoker(handler);

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://menu/api/menu/1");
        await invoker.SendAsync(request, CancellationToken.None);

        inner.LastRequest!.Headers.GetValues(CorrelationIdMiddleware.HeaderName)
            .Single()
            .Should().Be("req-hop-abc12345");
    }
}

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Features;
using System;

namespace SheetMusic.Api.Test.Infrastructure;

/// <summary>
/// Caps whatever request body limit an endpoint asks for, so tests can exceed it without sending hundreds
/// of megabytes. The server still does the enforcing, so this needs a Kestrel-hosted factory.
/// </summary>
public class RequestBodyLimitStartupFilter(long limit) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            var serverFeature = context.Features.GetRequiredFeature<IHttpMaxRequestBodySizeFeature>();
            context.Features.Set<IHttpMaxRequestBodySizeFeature>(new CappedFeature(serverFeature, limit));

            return nextMiddleware(context);
        });
        next(app);
    };

    private sealed class CappedFeature(IHttpMaxRequestBodySizeFeature inner, long limit) : IHttpMaxRequestBodySizeFeature
    {
        public bool IsReadOnly => inner.IsReadOnly;

        public long? MaxRequestBodySize
        {
            get => inner.MaxRequestBodySize;
            set => inner.MaxRequestBodySize = Math.Min(value ?? limit, limit);
        }
    }
}

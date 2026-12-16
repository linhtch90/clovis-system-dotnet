---
title: "Part 8: API Gateway — YARP Reverse Proxy + Per-Tenant Rate Limiting"
series: "Series 1: Building .NET Microservices from Scratch"
tags: [.net10, yarp, api-gateway, rate-limiting, reverse-proxy, lua]
date: 2026-03-05
---

## TL;DR

Build the Edge Gateway (`Clovis.EdgeGateway`) with YARP reverse proxy, Lua token bucket rate limiting, per-tenant quotas, RFC 9457 429 responses, and downstream circuit breaker integration.

## Why YARP?

| Feature | YARP | NGINX/Envoy |
|---------|------|-------------|
| **Native .NET** | ✅ | ❌ |
| **DI Integration** | ✅ | ❌ |
| **Middleware Pipeline** | ✅ | ❌ |
| **Config via Code** | ✅ | ❌ (YAML) |
| **Hot Reload** | ✅ | ✅ |
| **gRPC/HTTP/2** | ✅ | ✅ |

## Rate Limiter — Lua Token Bucket

```csharp
public sealed class RedisTokenBucketRateLimiter
{
    private readonly LuaScript _tokenBucketScript = LuaScript.Prepare(@"
        local key = KEYS[1]
        local capacity = tonumber(ARGV[1])
        local refillRate = tonumber(ARGV[2])
        local now = tonumber(ARGV[3])
        local requested = tonumber(ARGV[4])
        local ttl = tonumber(ARGV[5])

        local bucket = redis.call('HMGET', key, 'tokens', 'lastRefill')
        local tokens = tonumber(bucket[1])
        local lastRefill = tonumber(bucket[2])

        if tokens == nil then
            tokens = capacity
            lastRefill = now
        end

        local elapsed = now - lastRefill
        local refill = elapsed * refillRate
        tokens = math.min(capacity, tokens + refill)

        local allowed = 0
        local remaining = tokens
        local retryAfter = 0

        if tokens >= requested then
            tokens = tokens - requested
            allowed = 1
            remaining = tokens
        else
            allowed = 0
            remaining = tokens
            retryAfter = math.ceil((requested - tokens) / refillRate)
            if retryAfter < 1 then retryAfter = 1 end
        end

        redis.call('HMSET', key, 'tokens', tokens, 'lastRefill', now)
        redis.call('EXPIRE', key, ttl)

        return {allowed, remaining, retryAfter}
    ");

    public async Task<RateLimitResult> TryConsumeAsync(string tenantId, int tokens = 1, ...)
    {
        var result = await _database.ScriptEvaluateAsync(_tokenBucketScript, new
        {
            key = (RedisKey)$"{_options.KeyPrefix}{tenantId}",
            capacity = _options.DefaultPermitLimit,
            refillRate = (double)_options.DefaultPermitLimit / _options.DefaultWindow.TotalSeconds,
            now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            requested = tokens,
            ttl = (int)_options.DefaultWindow.TotalSeconds + 60
        });

        var values = (RedisResult[])result!;
        return new RateLimitResult((bool)values[0], (long)values[1], (long)values[2]);
    }
}
```

**Token Bucket Math:**
```
tokens = min(capacity, tokens + (now - lastRefill) * refillRate)
refillRate = capacity / windowSeconds
```

## Middleware — RFC 9457 429 Response

```csharp
public sealed class RateLimitMiddleware
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!_options.Enabled) { await _next(context); return; }

        var tenantId = context.Request.Headers["X-Tenant-Id"].FirstOrDefault() ?? "anonymous";
        var result = await _rateLimiter.TryConsumeAsync(tenantId);

        if (_options.EnableHeaders)
        {
            context.Response.Headers["X-RateLimit-Limit"] = _options.DefaultPermitLimit.ToString();
            context.Response.Headers["X-RateLimit-Remaining"] = Math.Max(0, result.RemainingTokens).ToString();
            context.Response.Headers["X-RateLimit-Reset"] = 
                DateTimeOffset.UtcNow.AddSeconds(result.RetryAfterSeconds > 0 ? result.RetryAfterSeconds : 60)
                    .ToUnixTimeSeconds().ToString();
        }

        if (!result.Allowed)
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.ContentType = "application/problem+json";

            var problem = new
            {
                type = "https://tools.ietf.org/html/rfc9110#section-15.5.4",
                title = "Too Many Requests",
                status = StatusCodes.Status429TooManyRequests,
                detail = $"Rate limit exceeded for tenant '{tenantId}'. Retry after {result.RetryAfterSeconds} seconds.",
                instance = context.Request.Path,
                correlationId = RequestContextHolder.Current.CorrelationId,
                tenantId,
                retryAfter = result.RetryAfterSeconds
            };

            await context.Response.WriteAsJsonAsync(problem);
            return;
        }

        await _next(context);
    }
}
```

**429 Response:**
```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.4",
  "title": "Too Many Requests",
  "status": 429,
  "detail": "Rate limit exceeded for tenant 'tenant-acme'. Retry after 5 seconds.",
  "instance": "/api/v1/transactions",
  "correlationId": "a1b2c3d4",
  "tenantId": "tenant-acme",
  "retryAfter": 5
}
```

## YARP Reverse Proxy + Polly Resilience

```csharp
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    .AddHttpClient((_, client) => client.Timeout = TimeSpan.FromSeconds(30))
    .AddStandardResilienceHandler(o =>
    {
        o.CircuitBreaker.FailureRatio = 0.5;
        o.CircuitBreaker.MinimumThroughput = 10;
        o.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(30);
        o.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(10);
        o.Retry.MaxRetryAttempts = 2;
        o.Retry.Delay = TimeSpan.FromMilliseconds(100);
        o.Retry.BackoffType = DelayBackoffType.Exponential;
        o.Retry.UseJitter = true;
    });

// appsettings.json
"ReverseProxy": {
  "Routes": {
    "ingestion": {
      "ClusterId": "ingestion-cluster",
      "Match": { "Path": "api/v1/transactions" }
    }
  },
  "Clusters": {
    "ingestion-cluster": {
      "Destinations": {
        "d1": { "Address": "http://ingestion-service:8081/" }
      }
    }
  }
}
```

## Correlation Propagation

```csharp
public sealed class CorrelationPropagationHandler : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var context = RequestContextHolder.Current;

        request.Headers.TryAddWithoutValidation("X-Correlation-Id", context.CorrelationId);
        request.Headers.TryAddWithoutValidation("X-Tenant-Id", context.TenantId);
        if (context.IdempotencyKey.HasValue)
            request.Headers.TryAddWithoutValidation("Idempotency-Key", context.IdempotencyKey.Value.Value);

        return base.SendAsync(request, ct);
    }
}
```

## Controller — Transaction Submission

```csharp
[ApiController]
[Route("api/v1")]
public sealed class TransactionsController : ControllerBase
{
    [HttpPost("transactions")]
    [ProducesResponseType(typeof(TransactionReceipt), 202)]
    [ProducesResponseType(typeof(TransactionReceipt), 200)]
    [ProducesResponseType(typeof(ProblemDetails), 409)]
    [ProducesResponseType(typeof(ProblemDetails), 422)]
    [ProducesResponseType(typeof(ProblemDetails), 429)]
    public async Task<ActionResult<TransactionReceipt>> SubmitTransaction(
        [FromBody] TransactionCommand command, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient("ingestion-service");
        var response = await client.PostAsJsonAsync("/api/v1/transactions", command, ct);

        if (response.StatusCode == HttpStatusCode.Conflict)
            return Conflict(await response.Content.ReadFromJsonAsync<ProblemDetails>(cancellationToken: ct));

        if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
            return StatusCode(422, await response.Content.ReadFromJsonAsync<ProblemDetails>(cancellationToken: ct));

        response.EnsureSuccessStatusCode();
        var receipt = await response.Content.ReadFromJsonAsync<TransactionReceipt>(cancellationToken: ct);

        return receipt!.IdempotentReplay ? Ok(receipt) : Accepted(receipt);
    }
}
```

## Configuration

```json
{
  "Clovis": {
    "EdgeGateway": {
      "RateLimit": {
        "Enabled": true,
        "RedisConnectionString": "localhost:6379",
        "Database": 2,
        "KeyPrefix": "clovis:ratelimit:",
        "DefaultPermitLimit": 1000,
        "DefaultWindow": "00:01:00",
        "EnableHeaders": true
      },
      "Downstream": {
        "Services": {
          "ingestion-service": {
            "BaseUrl": "http://localhost:8081/",
            "TimeoutSeconds": 30,
            "Resilience": {
              "CircuitBreakerEnabled": true,
              "FailureRatio": 0.5,
              "BreakDuration": "00:00:30",
              "RetryEnabled": true,
              "MaxRetries": 2
            }
          }
        }
      }
    }
  }
}
```

## Series 1 Complete! 🎉

| Part | Topic | Key Tech |
|------|-------|----------|
| 1 | Project Setup | Monorepo, Directory.Build.props, global.json |
| 2 | Domain-Driven Design | Records, Sealed RiskDecision, AsyncLocal |
| 3 | Observability | Correlation, RFC 9457, OTel, Serilog |
| 4 | Resilience | Polly Circuit Breaker, Bulkhead, Timeout, Retry |
| 5 | Two-Tier Cache | MemoryCache + Redis + Pub/Sub + Stampede |
| 6 | Idempotency | Lua SET NX PX, 24hr replay |
| 7 | Transactional Outbox | EF Core + MassTransit, SKIP LOCKED |
| 8 | API Gateway | YARP, Lua Token Bucket, 429 RFC 9457 |

---

**Next Series:** [Series 2: Cloud-Native Financial Platform Architecture](series-2-fintech-architecture/01-bounded-contexts.md) — Bounded contexts, CQRS, polyglot persistence, and zero-2PC reliability.
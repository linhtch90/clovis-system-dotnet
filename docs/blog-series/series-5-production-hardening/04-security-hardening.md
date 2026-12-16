---
title: "Part 4: Security Hardening — mTLS, Secrets Rotation, Audit Logging"
series: "Series 5: Advanced Topics & Production Hardening"
tags: [.net10, security, mtls, vault, secrets-rotation, audit-logging, compliance]
date: 2026-07-16
---

## TL;DR

Production-grade security: mTLS everywhere, HashiCorp Vault for secrets rotation, immutable audit logging, and compliance-ready controls.

## Security Layers

```
┌─────────────────────────────────────────────────────────────────┐
│                    DEFENSE IN DEPTH                              │
├─────────────────────────────────────────────────────────────────┤
│  Layer 1: Network       │ mTLS (Istio/Linkerd) + NetworkPolicy  │
│  Layer 2: Identity      │ SPIFFE/SPIRE + JWT + mTLS             │
│  Layer 3: Secrets       │ HashiCorp Vault + Auto-Rotation       │
│  Layer 4: Application   │ Input Validation + Output Encoding    │
│  Layer 5: Data          │ Encryption at Rest + Field-Level      │
│  Layer 6: Audit         │ Immutable Logs + Tamper Detection     │
└─────────────────────────────────────────────────────────────────┘
```

## Layer 1: mTLS Everywhere (Istio)

```yaml
# Istio PeerAuthentication - STRICT mTLS
apiVersion: security.istio.io/v1beta1
kind: PeerAuthentication
metadata:
  name: default
  namespace: clovis-system
spec:
  mtls:
    mode: STRICT

---
# DestinationRule for traffic policies
apiVersion: networking.istio.io/v1beta1
kind: DestinationRule
metadata:
  name: ingestion-service
  namespace: clovis-system
spec:
  host: ingestion-service.clovis-system.svc.cluster.local
  trafficPolicy:
    connectionPool:
      tcp:
        maxConnections: 1000
      http:
        h2UpgradePolicy: UPGRADE
        http1MaxPendingRequests: 1000
        http2MaxRequests: 1000
    loadBalancer:
      simple: LEAST_REQUEST
    tls:
      mode: ISTIO_MUTUAL
```

## Layer 2: SPIFFE/SPIRE Identity

```yaml
# SPIRE Agent DaemonSet
apiVersion: apps/v1
kind: DaemonSet
metadata:
  name: spire-agent
  namespace: spire
spec:
  selector:
    matchLabels:
      app: spire-agent
  template:
    metadata:
      labels:
        app: spire-agent
    spec:
      serviceAccountName: spire-agent
      containers:
      - name: spire-agent
        image: ghcr.io/spiffe/spire-agent:1.8.0
        args: ["run", "--config", "/run/spire/config/agent.conf"]
        volumeMounts:
        - name: spire-config
          mountPath: /run/spire/config
        - name: spire-data
          mountPath: /run/spire/data
        - name: socket
          mountPath: /run/spire/sockets
      volumes:
      - name: spire-config
        configMap:
          name: spire-agent-config
      - name: spire-data
        emptyDir: {}
      - name: socket
        hostPath:
          path: /run/spire/sockets
          type: DirectoryOrCreate
```

## Layer 3: HashiCorp Vault Secrets

```yaml
# Vault Agent Injector
apiVersion: apps/v1
kind: Deployment
metadata:
  name: vault-agent-injector
  namespace: vault
spec:
  replicas: 1
  template:
    spec:
      containers:
      - name: vault-agent-injector
        image: hashicorp/vault-k8s:1.5.0
        env:
        - name: VAULT_ADDR
          value: "https://vault.vault.svc:8200"
        - name: VAULT_NAMESPACE
          value: "clovis"

---
# Pod Annotation for Secret Injection
apiVersion: apps/v1
kind: Deployment
metadata:
  name: ingestion-service
spec:
  template:
    metadata:
      annotations:
        vault.hashicorp.com/role: "clovis-ingestion"
        vault.hashicorp.com/secret-volume-path: "/vault/secrets"
        vault.hashicorp.com/secret-volume-mount-path: "/vault/secrets"
    spec:
      containers:
      - name: ingestion-service
        volumeMounts:
        - name: vault-secrets
          mountPath: /vault/secrets
          readOnly: true
      volumes:
      - name: vault-secrets
        emptyDir:
          medium: Memory
```

### Secrets Structure

```hcl
# Vault KV v2 structure
path "clovis/prod/" {
  capabilities = ["read", "list"]
}

# Secrets:
# clovis/prod/postgres/password
# clovis/prod/redis/password
# clovis/prod/kafka/sasl-password
# clovis/prod/clickhouse/password
# clovis/prod/scylla/password
# clovis/prod/jwt/signing-key
# clovis/prod/mtls/ca-cert
# clovis/prod/mtls/server-cert
# clovis/prod/mtls/server-key
```

### Auto-Rotation

```hcl
# Vault Rotation Policy
path "clovis/prod/postgres/password" {
  capabilities = ["read", "update"]
  
  # Rotate every 24 hours
  rotation_period = "24h"
  
  # Grace period for old password
  rotation_grace_period = "1h"
  
  # Custom rotation function
  rotation_function = "postgres_rotate"
}

# PostgreSQL Rotation Function
CREATE OR REPLACE FUNCTION postgres_rotate()
RETURNS trigger AS $$
BEGIN
    ALTER USER postgres WITH PASSWORD NEW.password;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;
```

## Layer 4: Application Security

### Input Validation

```csharp
public sealed record TransactionCommand(
    [Required, StringLength(64)] string AccountId,
    [Required, StringLength(64)] string CounterpartyId,
    [Required, Range(0.01, 999999999.99)] decimal Amount,
    [Required, RegularExpression("^[A-Z]{3}$")] string Currency,
    [Required, StringLength(32)] string Region,
    [Required, StringLength(128)] string DeviceFingerprint,
    [MaxLength(1024)] Dictionary<string, string>? Metadata);

// FluentValidation for complex rules
public class TransactionCommandValidator : AbstractValidator<TransactionCommand>
{
    public TransactionCommandValidator()
    {
        RuleFor(x => x.AccountId)
            .NotEmpty()
            .Matches("^acc-[a-z0-9-]{1,60}$")
            .WithMessage("Invalid account ID format");
        
        RuleFor(x => x.Amount)
            .GreaterThan(0)
            .LessThanOrEqualTo(1_000_000)
            .WithMessage("Amount must be between 0.01 and 1,000,000");
        
        RuleFor(x => x.Currency)
            .Must(BeSupportedCurrency)
            .WithMessage("Unsupported currency");
        
        RuleFor(x => x.DeviceFingerprint)
            .NotEmpty()
            .MinimumLength(8)
            .MaximumLength(128);
    }
    
    private bool BeSupportedCurrency(string currency) => 
        new[] { "USD", "EUR", "GBP", "JPY", "CAD", "AUD" }.Contains(currency);
}
```

### Output Encoding

```csharp
// Automatic in ASP.NET Core with [ApiController]
// ProblemDetails already RFC 9457 compliant

// For manual HTML/JavaScript contexts:
public static class HtmlEncoder
{
    public static string Encode(string input) => 
        System.Net.WebUtility.HtmlEncode(input);
    
    public static string JavaScriptEncode(string input) => 
        System.Text.Encodings.Web.JavaScriptEncoder.Default.Encode(input);
}
```

### SQL Injection Prevention

```csharp
// ✅ Parameterized queries (EF Core)
var accounts = await db.AccountBalances
    .Where(a => a.TenantId == tenantId && a.AvailableBalance > amount)
    .ToListAsync();

// ✅ Raw SQL with parameters
await db.Database.ExecuteSqlRawAsync(
    "UPDATE account_balances SET version = version + 1 WHERE account_id = {0}", 
    accountId);

// ❌ NEVER: String interpolation
// await db.Database.ExecuteSqlRawAsync($"UPDATE ... WHERE account_id = '{accountId}'");
```

## Layer 5: Encryption at Rest

```yaml
# PostgreSQL TDE (Transparent Data Encryption)
# postgresql.conf
# shared_preload_libraries = 'pg_tde'
# pg_tde.master_key_provider = 'vault'
# pg_tde.vault_address = 'https://vault:8200'
# pg_tde.vault_token = '...'

# Redis Encryption
# redis.conf
# tls-port 6380
# port 0
# tls-cert-file /etc/redis/tls/redis.crt
# tls-key-file /etc/redis/tls/redis.key
# tls-ca-cert-file /etc/redis/tls/ca.crt

# Kafka SSL
# server.properties
# listeners=SSL://0.0.0.0:9093
# ssl.keystore.location=/etc/kafka/secrets/kafka.keystore.jks
# ssl.keystore.password=***
# ssl.key.password=***
# ssl.truststore.location=/etc/kafka/secrets/kafka.truststore.jks
# ssl.truststore.password=***
```

## Layer 6: Immutable Audit Logging

```csharp
public sealed class AuditLogService
{
    private readonly ILogger<AuditLogService> _logger;
    private readonly ImmutableAuditStore _store;
    
    public async Task LogAsync(AuditEvent auditEvent, CancellationToken ct)
    {
        // Enrich with context
        var enriched = auditEvent with
        {
            CorrelationId = RequestContextHolder.Current.CorrelationId,
            TenantId = RequestContextHolder.Current.TenantId,
            UserId = RequestContextHolder.Current.UserId,
            Timestamp = DateTimeOffset.UtcNow,
            TraceId = Activity.Current?.TraceId.ToString(),
            SpanId = Activity.Current?.SpanId.ToString()
        };
        
        // Write to immutable store (append-only)
        await _store.AppendAsync(enriched, ct);
        
        // Also log for real-time monitoring
        _logger.LogInformation(
            "AUDIT: {EventType} | Tenant: {TenantId} | User: {UserId} | Correlation: {CorrelationId} | Details: {Details}",
            enriched.EventType, enriched.TenantId, enriched.UserId, 
            enriched.CorrelationId, JsonSerializer.Serialize(enriched.Details));
    }
}

public sealed record AuditEvent(
    string EventType,
    string TenantId,
    string UserId,
    DateTimeOffset Timestamp,
    string? CorrelationId,
    string? TraceId,
    string? SpanId,
    Dictionary<string, object> Details);

// Immutable Store (Append-Only)
public interface IImmutableAuditStore
{
    Task AppendAsync(AuditEvent auditEvent, CancellationToken ct);
    Task<IReadOnlyList<AuditEvent>> QueryAsync(AuditQuery query, CancellationToken ct);
}

// Implementation: Append-only table with hash chaining
public sealed class PostgresAuditStore : IImmutableAuditStore
{
    public async Task AppendAsync(AuditEvent auditEvent, CancellationToken ct)
    {
        var previousHash = await _dbContext.AuditEvents
            .OrderByDescending(e => e.Sequence)
            .Select(e => e.Hash)
            .FirstOrDefaultAsync(ct) ?? "genesis";
        
        var hash = ComputeHash(previousHash, auditEvent);
        
        await _dbContext.Database.ExecuteSqlRawAsync(@"
            INSERT INTO audit_events (sequence, event_type, tenant_id, user_id, timestamp, 
                correlation_id, trace_id, span_id, details, previous_hash, hash)
            VALUES (@seq, @type, @tenant, @user, @ts, @corr, @trace, @span, @details, @prev, @hash)",
            new { seq = GetNextSequence(), type = auditEvent.EventType, 
                  tenant = auditEvent.TenantId, user = auditEvent.UserId,
                  ts = auditEvent.Timestamp, corr = auditEvent.CorrelationId,
                  trace = auditEvent.TraceId, span = auditEvent.SpanId,
                  details = JsonSerializer.Serialize(auditEvent.Details),
                  prev = previousHash, hash = hash });
    }
}
```

## Compliance Controls

| Standard | Control | Implementation |
|----------|---------|----------------|
| **PCI DSS** | Req 3.4 | PAN tokenization, TDE |
| **PCI DSS** | Req 8.2 | MFA + SPIFFE identity |
| **PCI DSS** | Req 10 | Immutable audit log |
| **GDPR** | Art 17 | Right to erasure (DLQ purge) |
| **GDPR** | Art 25 | Data protection by design |
| **SOX** | Sec 404 | Immutable ledger + audit trail |
| **SOC 2** | CC6.1 | mTLS + Vault secrets |

## What's Next

[Part 5: Cost Optimization — Right-Sizing, Spot Instances, Cold Tier](series-5-production-hardening/05-cost-optimization.md) — Iceberg on S3, ScyllaDB TWCS, ClickHouse TTL, and 70% cost reduction.
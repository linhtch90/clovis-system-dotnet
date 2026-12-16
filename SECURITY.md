# Security Policy

## Supported Versions

| Version | Supported |
|---------|-----------|
| 1.x (main) | ✅ Active |

## Reporting a Vulnerability

**Do not report security vulnerabilities through public GitHub issues.**

Instead, email **security@clovis-system.io** with:
- Description of the vulnerability
- Steps to reproduce
- Potential impact
- Suggested fix (if any)

We will acknowledge receipt within 48 hours and provide a timeline for remediation.

## Security Controls Implemented

### Authentication & Authorization
- **mTLS** between all services (Kubernetes service mesh)
- **JWT** validation at Edge Gateway (RS256, JWKS rotation)
- **RBAC** via Kubernetes RBAC and service mesh policies
- **API Keys** for external integrations with scopes

### Data Protection
- **Encryption at Rest**: PostgreSQL (TDE), Redis (AES-256), Kafka (SSL), ClickHouse/ScyllaDB (disk encryption)
- **Encryption in Transit**: TLS 1.3 everywhere
- **PII Masking**: Automatic redaction in logs, metrics, traces
- **Key Management**: HashiCorp Vault with automatic rotation

### Input Validation & Sanitization
- **Model Binding**: ASP.NET Core built-in validation (`[Required]`, `[Range]`, `[MaxLength]`)
- **SQL Injection**: EF Core parameterized queries only; raw SQL only in outbox relay with explicit review
- **XSS/Injection**: Output encoding, CSP headers, ProblemDetails only
- **Idempotency Keys**: Client-generated, validated for format

### Resilience & Availability
- **Circuit Breakers**: Polly (failure ratio 0.5, 30s break)
- **Bulkheads**: Max parallelism 100, queue 500
- **Timeouts**: 25ms deadline for risk, 30s default
- **Retries**: Exponential backoff with jitter, max 3 attempts
- **Rate Limiting**: Per-tenant Lua token bucket (1000/min default)

### Observability & Auditing
- **Audit Log**: Every financial transaction in ledger + outbox
- **Correlation**: `X-Correlation-Id` propagated end-to-end (W3C traceparent)
- **Immutable Events**: Kafka `acks=all`, transactional outbox
- **DLQ Quarantine**: Poison pills isolated to `clovis.dlq` topic
- **SIEM Export**: OTel → Loki/Prometheus/Tempo → Splunk/Datadog

### Network Security
- **Zero Trust**: No implicit trust between services
- **Egress Control**: Only allowed external endpoints
- **Network Policies**: Kubernetes NetworkPolicies per namespace
- **Service Mesh**: mTLS, traffic encryption, auth policies

### Dependency Security
- **SBOM**: Generated via `dotnet sbom` in CI
- **Vulnerability Scanning**: Trivy + Dependabot in GitHub Actions
- **Pinned Versions**: `global.json` + `Directory.Build.props`
- **License Compliance**: Automated check in CI

## Threat Model (STRIDE)

| Threat | Mitigation |
|--------|------------|
| **Spoofing** | mTLS, JWT validation, API keys |
| **Tampering** | TLS 1.3, immutable ledger, outbox |
| **Repudiation** | Audit logs, correlation IDs, signatures |
| **Information Disclosure** | PII masking, encryption, least privilege |
| **Denial of Service** | Rate limits, bulkheads, circuit breakers, KEDA |
| **Elevation of Privilege** | RBAC, zero trust, secret rotation |

## Compliance

- **PCI DSS**: Ledger service scope, tokenization for PAN
- **GDPR**: Right to erasure (DLQ replay with purge), DPO contact
- **SOX**: Immutable ledger, reconciliation, audit trail
- **SOC 2**: Observability, incident response, change management

## Incident Response

1. **Detect**: Prometheus alerts → PagerDuty → on-call
2. **Triage**: Severity classification (SEV-1 to SEV-4)
3. **Contain**: Circuit breakers, traffic shifting, feature flags
4. **Resolve**: Root cause analysis, fix, deploy
5. **Postmortem**: Blameless postmortem within 5 business days

## Security Checklist for Contributors

- [ ] No secrets in code (use `IConfiguration` + Vault)
- [ ] Input validation on all public endpoints
- [ ] Parameterized queries only (EF Core LINQ)
- [ ] PII not logged (use correlation IDs instead)
- [ ] Dependencies updated monthly (Dependabot)
- [ ] Security tests pass in CI
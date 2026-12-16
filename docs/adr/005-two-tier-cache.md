# ADR 005: Two-Tier Near-Cache (MemoryCache + Redis) with Pub/Sub Invalidation

**Status**: Accepted
**Date**: 2026-12-16

## Context
Need sub-millisecond reads for hot data (tenant rules, query results) with cluster-wide coherence.

## Decision
- **L1**: `Microsoft.Extensions.Caching.Memory` (in-process, <100µs)
- **L2**: `StackExchange.Redis` (distributed, <1ms)
- **Stampede Protection**: `ConcurrentDictionary<Key, Lazy<Task<T>>>` single-flight
- **Invalidation**: Redis Pub/Sub (`clovis:cache:invalidation`) → L1 eviction
- **TTL**: L1=5min, L2=1hr (configurable per cache)

## Consequences
- ✅ 100x faster reads for hot data
- ✅ Cluster coherence via Pub/Sub
- ✅ Stampede prevention on cache miss
- ⚠️ Eventual consistency (invalidations async)

## References
- [Cache Stampede Prevention](https://en.wikipedia.org/wiki/Cache_stampede)
- [Redis Pub/Sub](https://redis.io/docs/latest/develop/use/pubsub/)
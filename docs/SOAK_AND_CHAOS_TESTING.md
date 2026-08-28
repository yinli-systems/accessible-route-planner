# Soak and Chaos Testing

Use this after the short distributed k6 run passes. The soak job keeps steady pressure on the real Kubernetes path for 24 hours:

- API replicas behind the service
- Redis-backed distributed cache
- Kafka-backed worker path
- Postgres/PostGIS connection pools
- async-first safe-path cache miss handling

For a local disposable-stack check, use Docker Desktop only. The script refuses
Colima/Podman, explicitly targets the `desktop-linux` context, and removes only
its own `accesscity-drill` Compose project on exit.
It exercises two-API-replica failover, OSRM fault/recovery, and Redis/Postgres
fault/recovery:

```bash
DRILL_CONFIRM=YES tools/run-docker-desktop-resilience-drill.sh
```

The drill records initial health, API replica failover, PostgreSQL backup
creation, Redis and Postgres readiness failures, recovery health, and an actual
restore into an isolated disposable database under `work/resilience-drill-*/`.
It is local evidence, not a substitute for a staging/Kubernetes database
failover result.

After all tests, the explicitly authorized Panthera cleanup is separate and
scope-checked:

```bash
PANTHERA_CLEANUP_CONFIRM=YES tools/cleanup-panthera-docker-desktop.sh
```

It requires the Docker Desktop context/engine, matches only Panthera-named
containers, volumes, networks, and images, and never runs `docker system prune`.

To exercise OSRM fallback and recovery, start the disposable stack with the
fault override, call the safe-path endpoint, then recreate the API with the
normal Compose file:

```bash
docker --context desktop-linux compose -f docker-compose.yml -f docker-compose.osrm-fault.yml \
  up -d --force-recreate api
curl -sS -X POST http://127.0.0.1:8080/api/v1/routing/safe-path \
  -H 'Content-Type: application/json' \
  -d '{"start":{"x":-1.8904,"y":52.4862},"end":{"x":-1.8894,"y":52.4862},"profile":"standard","safetyWeight":0.5,"preferences":[]}'
docker --context desktop-linux compose up -d --force-recreate api
```

The response must be a documented fallback/availability status, never an
unbounded request or an unhandled 500; record the response and post-recovery
readiness with the drill artifacts.

## Run the Soak Test

```bash
kubectl apply -k deploy/kubernetes
kubectl -n accesscity rollout status deploy/accesscity-api
kubectl -n accesscity rollout status deploy/accesscity-worker

kubectl -n accesscity apply -f deploy/kubernetes/soaktest-configmap.yaml
kubectl -n accesscity delete job accesscity-soaktest --ignore-not-found
kubectl -n accesscity apply -f deploy/kubernetes/soaktest-job.yaml
kubectl -n accesscity logs -f job/accesscity-soaktest
```

To tune the load, change `SOAK_DURATION` and `SOAK_RATE` in `deploy/kubernetes/soaktest-job.yaml`, then delete and recreate the job.

## Success Criteria

- overall HTTP failure rate below 2%
- overall p95 below 1s and p99 below 3s
- `risk-score` p95 below 250ms
- `safe-path` p95 below 2.5s
- route job polling returns `200` when `safe-path` returns `202`
- no sustained Postgres connection pool exhaustion
- no sustained Kafka lag after worker recovery
- no API pod restart loop or memory growth trend

## Chaos Checks

Run these only in staging or a disposable namespace.

Delete one API pod while the soak test is running:

```bash
kubectl -n accesscity delete pod -l app=accesscity-api --field-selector=status.phase=Running --wait=false
kubectl -n accesscity rollout status deploy/accesscity-api
```

Expected result: a short blip at most; `safe-path` cache misses return `202`, and route job status remains visible through Redis even when polling lands on a different API pod.

Pause workers for 5 minutes:

```bash
kubectl -n accesscity scale deploy/accesscity-worker --replicas=0
sleep 300
kubectl -n accesscity scale deploy/accesscity-worker --replicas=1
```

Expected result: Kafka lag grows while workers are paused, then KEDA scales workers back out and lag drains without API latency collapse.

Force external dependency degradation in staging:

```bash
kubectl -n accesscity set env deploy/accesscity-api ExternalApis__Overpass__RealtimeHazardsEnabled=false
kubectl -n accesscity set env deploy/accesscity-api RiskScoring__RealtimeExternalSignalsEnabled=false
kubectl -n accesscity rollout status deploy/accesscity-api
```

Expected result: API traffic stays bounded by local PostGIS/cache work; public Overpass, Police, environmental, and weather APIs do not sit on the request hot path.

The async route job store also persists the request payload in Redis alongside a
pending-job index. The recovery hosted service scans that index after startup
and periodically thereafter, so a Redis/Kafka startup race is retried instead
of permanently losing the first scan. Kafka redelivery remains the primary
worker-level retry mechanism.

# Requirements: native Alertmanager and Grafana receivers

## Introduction

The generic alert webhook needs a HauntOps HMAC signature over a timestamp and the body. Alertmanager cannot produce it, so today a relay script is needed. These receivers accept the senders' own payloads, authenticated with a bearer token.

## Requirements

### 1. Alert token
1. A project owner can create, replace and delete one alert token per project. The value is shown once; only its SHA-256 hash and a short hint are stored.
2. Members who are not owners get 403; non-members get 404.
3. An alert token only delivers alerts to its own project. It cannot ingest logs, and a log ingestion token cannot deliver alerts.
4. Creating, replacing and deleting the token writes an audit entry without the value.

### 2. Receivers
1. `POST /api/v1/webhooks/alerts/{projectId}/alertmanager` accepts the Alertmanager webhook payload (version 4).
2. `POST /api/v1/webhooks/alerts/{projectId}/grafana` accepts the Grafana webhook contact point payload.
3. A missing, wrong, replaced or other-project token and an unknown project all get the same 401.
4. Bodies are limited to 256 KB and requests are rate limited like the generic webhook.
5. Unknown fields are ignored, because senders add fields between versions.
6. A body that is not a JSON object with a non-empty `alerts` array of at most 100 entries gets 400 and nothing is stored.

### 3. Incidents
1. Each firing alert opens one incident. Resolved alerts open nothing and change no incident.
2. A repeated notification for the same alert (same fingerprint and start time) opens no second incident. The same alert firing again later opens a new one.
3. Severity comes from the `severity` label: `critical`/`page`/`p1` to Critical, `error`/`high`/`p2` to High, `info`/`low`/`none`/`p4` to Low, anything else or missing to Medium.
4. The service comes from the `service`, then `job` label and is linked only on an exact match with a registered service. Unknown names are written into the description.
5. Title, description, labels and annotations are redacted before storage and cut to the column limits.
6. Incidents of a demo project are Demo; all others are Live. The source is `webhook:alertmanager` or `webhook:grafana`.
7. No investigation starts automatically.

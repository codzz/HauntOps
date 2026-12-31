# Contributing to HauntOps

Bug reports, integration reports and pull requests are welcome.

## Before you start

For anything larger than a small fix, open an issue first so we can agree on the approach.

## Run it

Follow [Try it in five minutes](README.md#try-it-in-five-minutes). You need Docker Engine 28 or later with Compose 2.24 or later.

## Run the tests

```
cd services/api && dotnet test
cd services/ai-worker && uv run pytest
cd apps/web && npm run lint && npm run e2e
```

For a change to Python code, also run the style and type checks. `--fix` repairs most style findings:

```
cd services/ai-worker && uv run ruff check ../.. && uv run mypy
```

The API and worker integration tests use Testcontainers, so they need Docker. The browser tests need the demo stack running.

## Pull requests

- Branch from `main` and keep each pull request to one change.
- Add a test for a bug fix or a new behaviour.
- Use conventional commit prefixes: `feat`, `fix`, `refactor`, `docs`, `test`, `chore`, `perf`, `ci`.
- Never commit secrets, tokens or real incident data.

## Security problems

Do not open a public issue. Report it privately through the repository's Security tab.

## Publishing images (maintainers)

`.github/workflows/images.yml` builds and tests the four images, and the light sandbox (`hauntops-sandbox:<version>-light`), on every pull request that touches them, and never publishes from one. It publishes to `ghcr.io/codzz/hauntops-*` only for a version tag, and only while the repository variable `PUBLISH_IMAGES` is `true`. A version that is already published is never replaced.

GitHub creates each new package as private. After the first publish, set the four packages to public once, in each package's settings.

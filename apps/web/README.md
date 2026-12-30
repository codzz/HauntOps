# HauntOps web app

The Next.js user interface. To install and run HauntOps, see the [main README](../../README.md).

For development, start the API first, then:

```bash
npm ci
npm run dev        # http://localhost:3000; passes /api on to API_BASE_URL (default http://localhost:8080)
npm run lint
npm run build
npm run e2e        # browser tests; they need the demo stack running
```

- `src/app/`: the pages. `src/components/`: the shared parts.
- `e2e/`: the Playwright tests.
- `video/`: scripts that record the README's demo GIF and take its screenshots from a running demo.

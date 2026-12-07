# CI/CD history

Investigations can read deployment and pipeline runs from the CI/CD a project already uses:

- **GitHub Actions**, for repositories on GitHub or GitHub Enterprise Server
- **GitLab CI**, for projects on gitlab.com or a self-hosted GitLab
- **Azure Pipelines**, for Azure DevOps repositories
- **Jenkins**, for any project

Each one is optional and set per project. A project owner configures it on the **Integrations** page, under *CI/CD*. The first three appear only when the project's repository is on that host. Jenkins is always offered. Saving runs a connection test straight away. HauntOps only reads build history.

## What happens during an investigation

A **deployment investigator** stage runs after the metrics stage. It reads runs from 24 hours before the incident start to the end of the investigation window. At most 100 runs are read per source. It keeps up to 10 of them as *Deployment* evidence:

- the last 5 successful runs that ended before the start
- every failed, cancelled or still running run in the hour before the start
- the first run after the start

If more than 10 qualify, the ones closest in time to the incident start are kept. Each item records the provider, pipeline, run number, status, commit, branch, start and end times, and a link to the run. The report's timeline shows them ("Deployed: …", "Pipeline failed: …").

The analyst uses these records:

- **A successful run that ended up to 2 hours before the start** supports the *deployment* hypothesis. That hypothesis says the release changed something besides application code, such as configuration, dependency versions or infrastructure.
- **A successful run of exactly the suspect commit, before the start,** supports the *code change* hypothesis: the change is shown to have shipped. It counts once, however many pipelines built that commit.
- **Log lines that mention a deploy, when CI/CD shows no successful run in the 24 hours before the start.** The deployment hypothesis is contradicted by that absence. This happens only when every connected source was opened and read in full. If a source failed, or returned a full page of runs, the analyst draws no conclusion from the missing deployment and says so. Absence counts for less than a record, and a deployment made outside the connected CI/CD would not appear.
- **Without connected CI/CD**, the analyst falls back to log lines that mention a deploy or release, as before. It lists the missing deployment records as unknown.

If a source cannot be read, the investigation records that as a limitation and goes on.

## Which runs count as deployments

Each source has a list of up to 20 pipeline names:

| Source | Names match |
|---|---|
| GitHub Actions | the workflow name or its file name, for example `Deploy` or `release.yml` |
| GitLab CI | the pipeline name, or its branch or tag (`ref`) |
| Azure Pipelines | the pipeline (build definition) name |
| Jenkins | the job name; jobs in folders are written `folder/job` (required, 1 to 20) |

An empty list means every run on the project's default branch. HauntOps then cannot tell a deployment from a test or lint run. Such runs count for less (0.6 instead of 0.9), the timeline calls them "Pipeline succeeded" rather than "Deployed", and the analyst notes that they are not confirmed to be deployments. Name matching ignores letter case.

## Credentials

GitHub Actions, GitLab CI and Azure Pipelines have no credential of their own. They use the token saved for the repository host, as described in [repositories.md](repositories.md):

| Source | Without a token | Token permission |
|---|---|---|
| GitHub Actions | public repositories | Actions: read (fine-grained token), plus Contents: read for the repository |
| GitLab CI | public projects | `read_api` (`read_repository` alone does not cover pipelines) |
| Azure Pipelines | public projects | Build (Read) |

Jenkins uses a user name and an API token, entered as `user:token`, or no authentication. Its server address must use HTTPS. Private addresses are refused unless `HAUNTOPS_ALLOW_PRIVATE_HOSTS=true` ([observability.md](observability.md#server-addresses)). If you change the address, enter the credential again: a saved credential is never sent to a new server.

When a project's repository moves to another host, that host's CI/CD integration is removed, and the audit trail records it.

## API calls

| Source | Connection test | Investigation |
|---|---|---|
| GitHub Actions | `GET /repos/{owner}/{repo}/actions/runs?per_page=1` | `GET /repos/{owner}/{repo}/actions/runs?created={start}..{end}` |
| GitLab CI | `GET /api/v4/projects/{path}/pipelines?per_page=1` | `GET /api/v4/projects/{path}/pipelines?updated_after=…&updated_before=…` |
| Azure Pipelines | `GET https://dev.azure.com/{org}/{project}/_apis/build/builds?$top=1` | the same with `minTime` and `maxTime` |
| Jenkins | `GET /job/{folder}/job/{name}/api/json?tree=name` for each job | `GET …/api/json?tree=builds[…]{0,50}` for each job |

## Known limits

- Only the last 50 builds of each Jenkins job are read. Runs that started before the 24-hour window are left out.
- GitHub Enterprise with a custom API address: the connection test uses `https://{server}/api/v3`. Investigations use the address saved on the GitHub integration.
- **Not checked against real accounts.** Each source is tested against a fake server that answers like the real API. None has been run against a real GitHub Actions, GitLab, Azure DevOps or Jenkins yet.

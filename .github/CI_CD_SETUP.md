# GitHub CI/CD Setup

The workflow in `workflows/ci-cd.yml` builds and tests the solution on every pull request to `main` and on every push to `main`. A successful direct push to `main` then publishes the API to Monostar.

## One-time GitHub setup

Open the repository's **Settings > Secrets and variables > Actions** and create these repository secrets:

| Secret | Value |
| --- | --- |
| `MONOSTAR_PUBLISH_HOST` | `site100170.siteasp.net` |
| `MONOSTAR_SITE_NAME` | `site100170` |
| `MONOSTAR_USERNAME` | The `userName` value in the Monostar publish settings file |
| `MONOSTAR_PASSWORD` | The `userPWD` value in the Monostar publish settings file |
| `MONOSTAR_CONNECTION_STRING` | The production SQL Server connection string from Monostar |
| `JWT_SECRET` | A new, long random JWT signing secret |
| `SMTP_SERVER` | SMTP hostname, e.g. `smtp.gmail.com` |
| `SMTP_SENDER_EMAIL` | The mailbox used to send password-reset emails |
| `SMTP_SENDER_NAME` | Optional display name for outgoing emails |
| `SMTP_PASSWORD` | SMTP app password or provider credential |

Create an optional GitHub Environment named `production` under **Settings > Environments**. Add required reviewers there if production deployments should need approval.

## Deployment behavior

- Pull requests to `main`: restore, build, test, and upload test results. No deployment.
- Pushes to `main`: the same checks run first. Deployment starts only when they succeed.
- The deployment creates `appsettings.Production.json` and injects the JWT secret into the published `web.config` only on the GitHub runner. Secrets are never committed to the repository.
- The API applies its Entity Framework migrations during application startup after deployment.
- SMTP is configured for TLS on port `587`. Do not create an `SMTP_PORT` secret; configure a different port in the workflow only if the chosen mail provider requires it.

Do not commit the Monostar `.publishSettings` file, publish-profile user files, `appsettings.Production.json`, database connection strings, or JWT secrets. Rotate any credential that was previously committed or shared in plaintext.

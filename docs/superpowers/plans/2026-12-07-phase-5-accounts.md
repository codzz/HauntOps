# Phase 5: Accounts and access, implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Teams can sign in with their identity provider, protect accounts with a second step, recover and change their own accounts by email, join by invitation, and administrators can look after every project.

**Architecture:** All of it lives in the API's `Auth` area plus a new `Email` area, with cards on the Settings page and new public pages next to `/login`. One table of single-use account tokens (hashed, expiring) serves password reset, invitations and email change. TOTP secrets are encrypted with the existing `SecretProtector`. OpenID Connect uses ASP.NET Core's handler and ends in the same session cookie as a password sign-in. Email is sent only when SMTP is configured; without it, the links are shown to the administrator to pass on.

**Tech Stack:** ASP.NET Core 10 (`Microsoft.AspNetCore.Authentication.OpenIdConnect`), EF Core 10 / PostgreSQL, MailKit for SMTP, Next.js web app (`qrcode` for the enrolment QR code), xUnit + Testcontainers, Playwright.

**Spec:** `docs/superpowers/plans/2026-12-06-roadmap.md`, Phase 5 rows and "What each later plan must settle first"; current behaviour in `docs/verification/gaps.md` (accounts rows).

## Global Constraints

- Local accounts keep working exactly as today; every new feature is off until configured or chosen by the user.
- OIDC through ASP.NET Core's handler, configured in `.env`; authorization code flow with PKCE; HTTPS authority only (the `OutboundGuard` private-address rule applies unless `HAUNTOPS_ALLOW_PRIVATE_HOSTS=true`).
- TOTP per RFC 6238: SHA-1, 30-second steps, 6 digits, one step of drift either way, a code is accepted once.
- 10 recovery codes, each single use, stored hashed, shown once.
- Email only when SMTP is configured. Without it, invitation and reset links are shown to the administrator to pass on.
- Tokens in links: 32 random bytes, base64url; only a SHA-256 hash is stored; single use; reset 1 hour, email change 24 hours, invitation 7 days.
- Every account change is audited (installation audit, no project), never with secrets, codes or tokens.
- The demo account cannot use any of this (no password, no MFA, no email change).
- Answers never reveal whether an email has an account (forgot password always 202).
- No Claude references anywhere in code, commits or docs.

## Review Focus

1. A password sign-in for an account with TOTP must never yield a full session without the second step, including by calling other endpoints with the pending cookie.
2. An OIDC sign-in must not take over an existing local account unless the provider says the email is verified, and must refuse disabled users.
3. A reset, invitation or email-change link used twice, after expiry, or after the user changed their password must fail.
4. Guessing TOTP or recovery codes must hit the per-account throttle.
5. An administrator adding themselves as owner of someone else's project must be audited and visible to that project's owners.

---

### Task 1: Account tokens and the email sender

**Files:**
- Modify: `services/api/HauntOps.Domain/Entities.cs` (new `AccountToken`, `AccountTokenPurpose`)
- Modify: `services/api/HauntOps.Infrastructure/Persistence/HauntOpsDbContext.cs`; new migration `AccountsPhase5`
- Create: `services/api/HauntOps.Api/Email/EmailSettings.cs`, `IEmailSender.cs`, `SmtpEmailSender.cs`, `AccountLinks.cs`
- Modify: `Program.cs`, `docker-compose.yml`, `.env.example`
- Test: `services/api/HauntOps.Tests/AccountTokenTests.cs`, `RecordingEmailSender.cs`

**Interfaces:**
- Produces: `AccountToken { Id, Purpose, UserId?, Email, PayloadJson, TokenHash, ExpiresAt, UsedAt?, CreatedByUserId?, CreatedAt }`; `AccountTokens.IssueAsync(db, purpose, userId, email, payload, lifetime, createdBy, ct) -> (AccountToken entity, string rawToken)`; `AccountTokens.RedeemAsync(db, purpose, rawToken, ct) -> AccountToken?` (marks used, null when unknown, used or expired); `IEmailSender.SendAsync(EmailMessage, ct)`; `EmailSettings.IsConfigured`; `AccountLinks.Build(publicUrl, path, rawToken) -> string` (null when `HAUNTOPS_PUBLIC_URL` is unset).
- Settings: `HAUNTOPS_PUBLIC_URL`, `HAUNTOPS_SMTP_HOST`, `HAUNTOPS_SMTP_PORT` (587), `HAUNTOPS_SMTP_SECURITY` (`starttls` | `tls`), `HAUNTOPS_SMTP_USERNAME`, `HAUNTOPS_SMTP_PASSWORD`, `HAUNTOPS_SMTP_FROM`.

- [ ] Write `AccountTokenTests`: a token redeems once; a second redeem returns null; an expired token returns null; a token of another purpose returns null; the stored hash is not the raw token.
- [ ] Run them; expect compile failure.
- [ ] Implement entity, migration, `AccountTokens`, `EmailSettings` (configured when host and from are set; `tls`/`starttls` only), `SmtpEmailSender` (MailKit, 10 s timeout, host checked by `OutboundGuard`), `AccountLinks`.
- [ ] Register `IEmailSender`; the test fixture replaces it with `RecordingEmailSender` and sets SMTP and public URL settings.
- [ ] Tests pass; commit `feat: single-use account tokens and an SMTP sender`.

### Task 2: Password reset

**Files:** Create `services/api/HauntOps.Api/Auth/RecoveryEndpoints.cs`; modify `AccountEndpoints.cs` (admin reset link); test `PasswordResetTests.cs`.

**Interfaces:**
- `POST /api/v1/auth/forgot-password {email}` → always 202. Sends a reset email when SMTP is configured and the account exists, is live, enabled and has a local password.
- `POST /api/v1/auth/reset-password {token, password}` → 204; sets the password, clears `MustChangePassword`, new `SessionStamp`, closes live connections. 400 "This link is no longer valid." otherwise.
- `POST /api/v1/users/{id}/reset-link` (admin) → `{ link, expiresAt, emailed }`; emails it when SMTP is configured; the link is always returned so it can be passed on.
- `/config` gains `emailEnabled`.

- [ ] Tests: forgot-password answers 202 for unknown and known emails alike and only the known one gets mail; the link resets the password and ends old sessions; a reused link, an expired link and a link older than a later password change fail; the demo user and disabled users get no mail; the admin link works without SMTP.
- [ ] Watch them fail; implement; pass. A token is invalid once `SessionStamp` differs from the stamp recorded in its payload.
- [ ] Commit `feat: password reset by email or an administrator's link`.

### Task 3: Invitations

**Files:** `services/api/HauntOps.Api/Auth/InvitationEndpoints.cs`; test `InvitationTests.cs`.

**Interfaces:**
- `POST /api/v1/users/invitations {email, isAdmin, projectId?, role?}` (admin) → `{ id, link, expiresAt, emailed }`. 409 when a user with that email exists.
- `GET /api/v1/users/invitations` (admin) → pending ones; `DELETE /api/v1/users/invitations/{id}` revokes.
- `GET /api/v1/invitations/{token}` (anonymous) → `{ email, expiresAt }` or 404.
- `POST /api/v1/invitations/accept {token, displayName, password}` → creates the user (the email from the invitation, never from the request), adds the project membership if any, signs in.

- [ ] Tests: accept creates the account with the invited email and role and signs in; a second accept fails; a revoked invitation fails; an existing email is refused at invite and at accept; a project member invitation adds the membership; only admins invite.
- [ ] Fail, implement, pass; commit `feat: invite people by email or link`.

### Task 4: Changing email

**Files:** extend `RecoveryEndpoints.cs` and `AccountEndpoints.cs` (`PATCH /users/{id}` accepts `email`); test `EmailChangeTests.cs`.

**Interfaces:**
- `POST /api/v1/auth/email {newEmail, currentPassword}`: with SMTP, sends a confirmation link to the new address and a notice to the old one, returns 202 `{ pending: true }`; without SMTP, changes it at once and returns 200 with the user.
- `POST /api/v1/auth/email/confirm {token}` → 200 with the user; 409 if the address was taken in the meantime.
- Admin `PATCH /users/{id} {email}` changes it directly (audited).

- [ ] Tests: wrong password is refused; a taken address is refused; with SMTP the address changes only after confirming and the old address is notified; without SMTP it changes at once; the demo account is refused; an admin can change a user's email.
- [ ] Fail, implement, pass; commit `feat: change email with confirmation`.

### Task 5: TOTP and recovery codes

**Files:**
- Modify `Entities.cs` (`User.TotpSecret` encrypted, `User.TotpEnabledAt`, `User.TotpLastStep`, `User.RecoveryCodeHashes` as a string array); migration.
- Create `services/api/HauntOps.Api/Auth/Totp.cs`, `MfaEndpoints.cs`; modify `AuthEndpoints.cs` (login) and `Program.cs` (a second cookie scheme `hauntops-mfa`, 5 minutes, path `/api/v1/auth/login`).
- Test `TotpTests.cs` (RFC 6238 vectors), `MfaTests.cs`.

**Interfaces:**
- `Totp.Compute(byte[] secret, long step) -> string`; `Totp.Verify(secret, code, now, lastStep) -> long?` (the matched step).
- `POST /auth/mfa/setup` → `{ secret, otpauthUri }` (stored, not yet enabled); `POST /auth/mfa/enable {code}` → `{ recoveryCodes }`; `POST /auth/mfa/disable {password, code}`; `POST /auth/mfa/recovery-codes {password, code}` → new codes.
- Login: a correct password for an account with TOTP answers 200 `{ mfaRequired: true }` and sets only the pending cookie. `POST /auth/login/mfa {code}` (TOTP or recovery code) finishes it. Failures count in `LoginThrottle`.
- Admin `POST /users/{id}/reset-mfa` turns it off for a user who lost the device.
- `UserDto` gains `MfaEnabled`.

- [ ] Tests: the RFC 6238 SHA-1 vectors; a code is not accepted twice; a pending cookie cannot reach `/auth/me` or any other endpoint; a recovery code works once; too many wrong codes lock the account like wrong passwords; disable needs password and code; admin reset works and is audited; changing password does not disable MFA.
- [ ] Fail, implement, pass; commit `feat: two-step sign-in with an authenticator app`.

### Task 6: OpenID Connect

**Files:**
- Create `services/api/HauntOps.Api/Auth/OidcSettings.cs`, `OidcSignIn.cs`, `ExternalLogin` entity (Provider, Subject, UserId, CreatedAt) and migration.
- Modify `Program.cs`, `AuthEndpoints.cs` (`/config` gains `oidc: { enabled, displayName }`).
- Test `OidcTests.cs` with a fake issuer (static `OpenIdConnectConfiguration`, an RSA signing key, and a backchannel handler that answers the token endpoint).

**Interfaces:**
- Settings: `HAUNTOPS_OIDC_AUTHORITY`, `HAUNTOPS_OIDC_CLIENT_ID`, `HAUNTOPS_OIDC_CLIENT_SECRET`, `HAUNTOPS_OIDC_DISPLAY_NAME` (default "single sign-on"), `HAUNTOPS_OIDC_AUTO_CREATE` (false), `HAUNTOPS_OIDC_ALLOWED_DOMAINS` (comma list, empty = any when auto-create is on), `HAUNTOPS_OIDC_SCOPES` (default `openid profile email`).
- `GET /api/v1/auth/oidc/start?next=/path` challenges; callback `/api/v1/auth/oidc/callback`; afterwards redirects to `HAUNTOPS_PUBLIC_URL` + the safe `next` path, or to `/login?sso=<reason>` on refusal.
- `OidcSignIn.ResolveAsync(db, claims, settings, ct) -> (User? user, string? refusal)`: by (issuer, sub) first; else by email only when `email_verified` is true, linking the subject; else create when auto-create allows the domain; disabled users refused.

- [ ] Tests (resolver): known subject signs in; a verified email links an existing local account; an unverified email does not; auto-create off refuses; auto-create respects the domain list; disabled refused. (Flow): start redirects to the authority with PKCE; a callback with a valid code yields the session cookie and `/auth/me` works; a forged state is refused.
- [ ] Fail, implement, pass; commit `feat: single sign-on with OpenID Connect`.

### Task 7: Administrators look after every project

**Files:** `services/api/HauntOps.Api/Admin/ProjectAdminEndpoints.cs`; test `ProjectAdministrationTests.cs`.

**Interfaces:**
- `GET /api/v1/admin/projects?skip&take&sort&dir&q` → `{ id, name, owners: [{id, displayName}], memberCount, incidentCount, createdAt }`, `X-Total-Count`.
- `POST /api/v1/admin/projects/{id}/owners {userId}` → adds the user as owner or promotes them; audited on the project (owners see it) and installation-wide.
- `DELETE /api/v1/admin/projects/{id}` → deletes like an owner would; audited installation-wide.

- [ ] Tests: non-admins get 403; the list shows projects the admin is not a member of; adding an owner works for a project without active owners and is in that project's audit trail; deleting works; a disabled user cannot be made owner.
- [ ] Fail, implement, pass; commit `feat: administrators manage every project`.

### Task 8: Web pages, docs and browser tests

**Files:**
- Create `apps/web/src/app/forgot-password/page.tsx`, `reset-password/page.tsx`, `invite/page.tsx`, `confirm-email/page.tsx`, `login/mfa` step inside `login/page.tsx`.
- Create components `security-card.tsx` (MFA enrol with QR, recovery codes, disable), `email-card.tsx`, `invitations-card.tsx`, `admin-projects-card.tsx`; extend `user-actions.tsx` (reset link, reset MFA, change email).
- Modify `apps/web/src/lib/types.ts`, `login/page.tsx` (SSO button, forgot link, `?sso=` message).
- E2E: `apps/web/e2e/accounts.spec.ts`.
- Docs: new `docs/accounts.md`; `CHANGELOG.md`, `README.md`, `.env.example`, `docs/operations.md`, `docs/verification/gaps.md`, contracts if the generator covers these DTOs.

- [ ] E2E tests: an admin invites a user, copies the link, the user accepts and lands signed in; a user turns on two-step sign-in with a code computed in the test from the shown secret, signs out, and needs a code to sign in; the admin's reset link sets a new password; an admin adds themselves as owner of another user's project from Settings.
- [ ] Fail, implement, pass; run the full API, worker and browser suites; commit `feat: account pages for sign-in, recovery, invitations and two-step sign-in` and `docs: accounts and access`.

## Not in this phase (recorded in gaps.md)

- Requiring MFA for everyone, WebAuthn/passkeys, SAML, SCIM provisioning, and group-to-role mapping from the identity provider.
- Real-provider checks (Entra ID, Okta, Google, Keycloak) and a real SMTP server: tested against fakes only until someone runs them.

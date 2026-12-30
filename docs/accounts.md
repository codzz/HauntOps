# Accounts and access

HauntOps keeps its own accounts. On top of email and password, it offers single sign-on, two-step sign-in, email for password reset and invitations, and administrator tools for every project. Each of these is off until you set it up, and local accounts keep working either way.

## The public address

Links in emails and invitations need the address people use to open HauntOps:

```
HAUNTOPS_PUBLIC_URL=https://hauntops.example.com
```

Without it, HauntOps cannot build reset or invitation links, and single sign-on stays off.

## Email (SMTP)

```
HAUNTOPS_SMTP_HOST=smtp.example.com
HAUNTOPS_SMTP_PORT=587
HAUNTOPS_SMTP_SECURITY=starttls        # or tls for implicit TLS, usually port 465
HAUNTOPS_SMTP_USERNAME=hauntops
HAUNTOPS_SMTP_PASSWORD=...
HAUNTOPS_SMTP_FROM=hauntops@example.com
```

TLS is required. With email configured, HauntOps sends:

- **Password reset links** from "Forgot password?" on the sign-in page. The answer, and the work done before answering, are the same whether or not the address has an account. Signing in works the same way. The email is sent in the background from a queue in memory: one asked for just before the API restarts can be lost, so ask again if it does not arrive. [One limit](security.md#known-limits): emails are sent one after another, so when yours arrives can hint at whether another one was sent just before it. A link works once, within an hour, and stops working if the password changes another way.
- **Invitations**, valid for 7 days.
- **Email change confirmations** to the new address, valid for 24 hours, and a notice to the old address. Only the newest link works. A password change or sign-out everywhere voids it, and confirming ends the sessions signed in under the old address.

Without email, nothing is sent:

- "Forgot password?" tells people to ask an administrator.
- Administrators copy reset and invitation links from Settings and pass them on privately.
- People change their email at once, after confirming their password, unless single sign-on is on. Then an administrator changes it, because an address nobody confirmed could later be matched to someone else's single sign-on identity.

Tokens are random, single use, and only their SHA-256 hash is stored. They travel in the link's fragment (`#token=`), so they never reach a server log, and the page removes them from the address bar once read.

## Invitations

In **Settings → Invitations**, an administrator enters an email address and chooses whether the person becomes an administrator. The person opens the link, picks a name and password, and is signed in. The account always gets the invited address, whatever the request says. Pending invitations can be revoked.

The API also accepts a project and role (`POST /api/v1/users/invitations` with `projectId` and `role`), which adds the membership when the invitation is accepted.

## Two-step sign-in (TOTP)

Anyone with a password can turn it on in **Settings → Two-step sign-in**, with an authenticator app (RFC 6238: SHA-1, 30-second codes, 6 digits). Starting the setup asks for the password, so a session left open cannot enrol someone else's device. Turning it on ends the account's other sessions.

- The secret is encrypted with `HAUNTOPS_ENCRYPTION_KEY`, so two-step sign-in needs that key.
- A code is accepted once, also when two requests send it at the same moment. Reset, invitation and email-change links work the same way.
- Ten recovery codes are shown once. Each one replaces a code once. New ones can be made at any time with the password and a current code.
- After the password, the browser holds only a five-minute "pending" cookie. It is sent only to the sign-in path and is never accepted as a session.
- Wrong codes count toward the same per-account lock as wrong passwords, also when turning two-step sign-in off or making new recovery codes. A correct password does not clear the count before the code is right.
- Turning it off needs the password and a code. An administrator can turn it off for someone who lost their device (**Users → actions → Turn off two-step sign-in**). This is audited.

Accounts that sign in with single sign-on use their identity provider's two-step sign-in instead.

## Single sign-on (OpenID Connect)

```
HAUNTOPS_OIDC_AUTHORITY=https://login.example.com/realms/acme   # https only
HAUNTOPS_OIDC_CLIENT_ID=hauntops
HAUNTOPS_OIDC_CLIENT_SECRET=...
HAUNTOPS_OIDC_DISPLAY_NAME=Acme SSO            # the button reads "Sign in with Acme SSO"
HAUNTOPS_OIDC_SCOPES=openid profile email      # the default
HAUNTOPS_OIDC_AUTO_CREATE=false
HAUNTOPS_OIDC_ALLOWED_DOMAINS=acme.com,acme.co.uk
```

Register `<HAUNTOPS_PUBLIC_URL>/api/v1/auth/oidc/callback` as the redirect URI with your provider. HauntOps uses the authorization code flow with PKCE, through ASP.NET Core's OpenID Connect handler, and ends in the same session as a password sign-in.

Who gets in:

1. **Someone signed in through the provider before** is found by the provider's subject, even if their email has changed since.
2. **Someone with an existing HauntOps account** is linked by email, but only when the provider says the email is verified (`email_verified`). An unverified email never takes over an account.
3. **Anyone else** gets an account only with `HAUNTOPS_OIDC_AUTO_CREATE=true`, and only from the allowed domains when that list is set. These accounts have no password and are never administrators.

Disabled accounts are refused. A refusal returns to the sign-in page with the reason. The demo account cannot be linked.

## Administrators and projects

**Settings → All projects** lists every project on the installation, with its owners, member count and incident count, including projects the administrator is not a member of.

- **Make me owner** adds the administrator as an owner, or promotes them if they are already a member. Use it for a project whose owners left. The API can make any active user owner (`POST /api/v1/admin/projects/{id}/owners`).
- **Delete** removes a project and everything in it.

Both actions are recorded in the project's audit trail, where its owners see them, and in the installation audit trail.

## Not done yet

- Requiring two-step sign-in for everyone, passkeys or WebAuthn, SAML, SCIM provisioning, and mapping identity provider groups to roles.
- Checks against real identity providers (Entra ID, Okta, Google, Keycloak) and a real SMTP server. Everything here is tested against fakes: an in-memory identity provider with its own signing key, and a recording email sender.

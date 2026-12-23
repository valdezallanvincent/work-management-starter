# 0011. Sign access tokens with a key pair

Status: accepted

## Context

The API used to sign access tokens with one shared secret (HMAC). Whoever can check such a token can also
create one. That is fine while one process does both. With the services from
[ADR 0010](0010-microservices-as-an-option.md), each would need the secret, and a leak in the smallest one
would let somebody sign in as an administrator.

## Decision

- Sign with ES256. Only the API has the private key.
- The API publishes the public key at `/.well-known/jwks.json`. The services download it and remember it.
- The single process uses the same keys, so there is only one way in which tokens are made and checked.

## Alternatives considered

- **Keep the shared secret.** Simplest, and enough for one process.
- **RS256.** The oldest and most widely supported choice. Its signatures are four times as long (256 instead
  of 64 bytes), and they are part of every request. ES256 is supported by all current libraries.
- **Give each service the public key as a setting.** The services would not need the API when they start, but
  changing the key would mean changing every service.
- **Check tokens only in nginx or a gateway** and pass the user on in a header. The services would be
  simpler, but would believe anyone who can reach them directly.
- **An external identity provider.** Still the better choice for production, see
  [ADR 0008](0008-password-hashing-without-identity-store.md). The services would only need another address
  for the public key.

## Consequences

- A service cannot accept requests until it has read the public key from the API once.
- The key is harder to make by hand than a random text. `scripts/new-env` does it.
- The API knows one key at a time. After a change, access tokens from before are refused, and clients get a
  new one with their refresh token.

## When to revisit

When keys have to change regularly without refusing any token, publish the old and the new public key side by
side for as long as old tokens are valid.

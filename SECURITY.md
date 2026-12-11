# Security policy

## Scope

MemWard is a client-side tamper-*resistance* library. By design it can be bypassed by someone
who reads its source, extracts keys from a game build, or patches the game. Reports like
"I can decode a ProtectedInt after reading the source", or "I extracted the HMAC key from my own
build", describe the documented threat model ([README](README.md#why-and-what-it-does-not-do)),
not vulnerabilities.

In scope, for example:

- A way to edit a protected value or a signed save **without** knowing the algorithm or the key
  that is not detected (e.g. a checksum or MAC weakness, a parser accepting unauthenticated data).
- A signed save that loads with different contents than were signed (parser ambiguity).
- Crashes, hangs or excessive allocation when loading attacker-supplied save data.
- Timing leaks in tag comparison.
- False claims in the documentation that could lead users to rely on protection that does not exist.

## Supported versions

There is no release yet; fixes go to `main`.

## Reporting

Please use GitHub's **private vulnerability reporting**
(Security tab, then "Report a vulnerability") rather than a public issue. Include a minimal
reproduction if you can. You should get a first response within a week. Please allow up to 90 days
before public disclosure, or less by agreement once a fix is out.

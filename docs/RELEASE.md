# Releases and update signing

A release is built by `.github/workflows/release.yml` after a pull request from `development` is merged into
`release`. Every release carries `SHA256SUMS.txt` and its signature `SHA256SUMS.txt.sig`.

## How updates are verified

- CI signs `SHA256SUMS.txt` with the **UPDATE_SIGNING_KEY** secret (ECDSA P-256, SHA-256, DER signature via
  `openssl dgst -sign`) and checks the signature again with the public key before the release is created.
- The **UPDATE_PUBLIC_KEY** variable is built into the app (`-p:UpdatePublicKey`, stored as assembly metadata of
  `ExileLens.Infrastructure`).
- "Download and install" is offered only when the signature verifies with the built-in key and the checksum file lists
  the package. The download is then hashed while it streams and must match. In every other case (no key in the build,
  no signature, wrong signature, no checksum) the update can only be downloaded by hand from the release page.
- The `version` job fails the release before anything is built when the secret or the variable is missing, or when the
  two halves do not belong together. Only the `version` and `release` jobs can read the private key.

Builds made locally (without `-p:UpdatePublicKey`) contain no key and never install updates automatically.

## Generating the key pair (once)

In PowerShell 7 (`pwsh`). Nothing is printed and nothing is written to disk:

```powershell
$ec      = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
$private = [Convert]::ToBase64String($ec.ExportPkcs8PrivateKey())
$public  = [Convert]::ToBase64String($ec.ExportSubjectPublicKeyInfo())
$ec.Dispose()
```

Store the private key as the **UPDATE_SIGNING_KEY** secret and the public key as the **UPDATE_PUBLIC_KEY** variable
(Settings → Secrets and variables → Actions), back the private key up in a password manager, then clear it:

```powershell
Set-Clipboard $private   # paste into the secret and into your password manager
Set-Clipboard $public    # paste into the variable; it starts with MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE
Set-Clipboard -Value ' '; Remove-Variable ec, private, public
```

With the GitHub CLI instead:

```powershell
$private | gh secret set UPDATE_SIGNING_KEY --repo IgorBabayan/exile-lens
gh variable set UPDATE_PUBLIC_KEY --repo IgorBabayan/exile-lens --body $public
```

Never paste the private key into a chat, issue or commit.

## Keep the key forever

Installed copies accept only updates signed with the key they were built with. If the private key is lost or
replaced, existing installs refuse every later update and users have to download and reinstall by hand. Releases
made before update signing existed (no `SHA256SUMS.txt.sig`) do not check signatures, so the first signed release
protects only the updates that come after it.

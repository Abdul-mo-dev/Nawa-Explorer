# Native Windows approval administration

Nawa includes a standalone C# administrator tool, **nawa-approval**, for the existing offline PC-approval workflow. It issues approvals with the administrator's existing signing key, lists the issuance ledger, creates encrypted backups, and restores a matching encrypted backup on a replacement Windows account. It does not need Node.js, npm, the earlier app, or a PowerShell subprocess.

The trusted authority remains **256e8ffe589e53b487bde88c**. The tool reads the same embedded public authority as Nawa's release verifier. There is no `init` command, authority replacement option, automatic approval, or new-authority generation. The signing key is never included in source, desktop, CLI, or administrator publications.

## Run the tool

On the approving administrator's Windows computer, use the Windows account that owns the existing key. The default store is:

```text
%LOCALAPPDATA%\Nawa-License-Authority\issuer-private.dpapi
```

It retains the original current-user Windows DPAPI format containing the PKCS#8 private key, with no extra entropy. An existing matching store from the earlier administrator utility opens directly; no private-key migration or export is required. `issuer-public.json` and `issued.jsonl` retain their existing formats.

### From a complete Windows publication

Open PowerShell in the publication folder:

```powershell
.\admin\nawa-approval.exe help
```

Keep the complete `admin` directory together. It has its own self-contained runtime and dependencies; it is separate from the desktop's `Nawa.exe` and the command-line app's `cli\nawa.exe`. The administrator utility operates only on Windows. Its help output can be viewed on other platforms, but signing-key operations require Windows DPAPI.

### From the standalone source

With the .NET 10 SDK, open PowerShell in the directory containing `Nawa.slnx`:

```powershell
dotnet restore .\tools\Nawa.ApprovalAdmin\Nawa.ApprovalAdmin.csproj --locked-mode --disable-parallel -m:1
dotnet build .\tools\Nawa.ApprovalAdmin\Nawa.ApprovalAdmin.csproj -c Release --no-restore -m:1 /p:UseSharedCompilation=false
dotnet run --project .\tools\Nawa.ApprovalAdmin\Nawa.ApprovalAdmin.csproj -c Release --no-build -- help
```

To run another command from source, replace `help` after `--` with that command and its arguments. Building this utility requires no signing key. Building and copying it do not create permission to approve a PC.

## Issue a PC approval

1. On the target PC, launch the Windows Release app under the Windows account that will use Nawa. Export its `.nawa-request` from the approval window.
2. Transfer the request to the approving administrator by an appropriate channel.
3. Review the PC and issue its approval:

```powershell
.\admin\nawa-approval.exe issue --request "C:\Approvals\PC-01.nawa-request" --licensee "Owner / PC-01" --out "C:\Approvals\PC-01.nawa-license"
```

The output folder must already exist. The output name must end in `.nawa-license`. Existing files are preserved; choose a new name if the destination already exists. Labels contain 1–200 characters. The result reports the license ID, destination and expiry. The license file contains its signed JSON envelope, and the issuance record is appended to the private administrator directory's ledger.

4. Transfer the `.nawa-license` back to the target PC and import it in the approval window. Nawa checks the existing authority signature, PC identity, expiry and possession of the device's nonexportable private key before continuing.

The administrator tool validates the request's proof of key possession and hashed identities before signing. Requests normally use a TPM-backed device key. If the target explicitly selected a software key because TPM was unavailable, review the weaker binding and add `--allow-software` to that individual issuance command. There is no silent fallback. A valid request is proof of possession, not remote TPM attestation.

### Optional expiry

Add a date or an ISO timestamp with an explicit timezone:

```powershell
.\admin\nawa-approval.exe issue --request "C:\Approvals\PC-01.nawa-request" --licensee "Owner / PC-01" --out "C:\Approvals\PC-01-renewed.nawa-license" --expires "2027-12-31"
```

A date-only value means **23:59:59.999 UTC at the end of that date**. For another precise instant, use a timestamp such as `2027-12-31T23:59:59.000Z` or one with a UTC offset. Expiry must be in the future; omitting it creates no expiry. Offline expiry uses the PC clock. Renewals use a new output filename and are imported explicitly.

If the license file was written but appending its ledger entry failed, the utility reports that distinction. Preserve and use the written license; resolve the ledger problem rather than issuing another license just to repeat recordkeeping.

## View issued approvals

```powershell
.\admin\nawa-approval.exe list
```

The command displays the existing JSON-lines ledger: license IDs, labels, machine names, hashed identities, issue times and expiry. It does not issue another approval or decrypt the private key to list records. The viewer is bounded to 16 MiB; preserve an archive if the ledger becomes larger. Deleting a ledger entry does not revoke a signed license already delivered to another PC.

## Create an encrypted backup

Use an existing destination folder **outside source repositories and distribution folders**:

```powershell
.\admin\nawa-approval.exe backup --out "E:\Private backups\Nawa-approval-key.pem"
```

The tool prompts for a hidden password of at least 16 characters and asks you to confirm it. Passwords are not accepted in arguments, environment variables or redirected input. It creates a password-encrypted PKCS#8 PEM using AES-256-CBC with PBKDF2-SHA256 and 600,000 iterations. Existing backup files are never replaced. Keep the backup and its password separately.

The DPAPI file alone cannot be recovered under an unrelated Windows account without the original account's DPAPI protection context. An encrypted PEM backup is the portable recovery route. Neither the backup nor the live key directory belongs in a distributed Nawa folder or repository.

## Restore the same authority

On the replacement administrator Windows account, run:

```powershell
.\admin\nawa-approval.exe restore --from "E:\Private backups\Nawa-approval-key.pem"
```

Enter the hidden backup password. The backup must be an encrypted PKCS#8 PEM whose public key matches the authority already embedded in this build. The original utility's compatible encrypted PEM backups are accepted. Unencrypted private keys, combined PEM files and another authority's key are refused.

Restore creates a current-user DPAPI copy and protects its folder for that Windows account and SYSTEM. It preserves an existing key instead of replacing it. The destination must be empty, or contain only its existing public metadata and ledger/lock files; the utility refuses to change permissions on a folder containing unrelated data. Public metadata must also match this authority. If the existing key is damaged or belongs to a different account, preserve it and restore into a separate explicitly chosen administrator directory.

Every command accepts `--admin-dir` for an explicit real directory:

```powershell
.\admin\nawa-approval.exe restore --from "E:\Private backups\Nawa-approval-key.pem" --admin-dir "C:\Private Nawa approval"
.\admin\nawa-approval.exe list --admin-dir "C:\Private Nawa approval"
```

Use the same `--admin-dir` for later issue/backup operations. Private store and backup locations cannot be inside a checkout or publication, and linked/reparse-point paths are refused. Restore never changes Nawa's embedded authority or generates a substitute signing key. Without the original protected key or its matching encrypted backup, this tool cannot recover the authority.

## Compatibility and scope

Device requests retain the `.nawa-request` JSON envelope, 2,048-bit device public key, and RSA PKCS#1/SHA-256 proof. Licenses retain the `.nawa-license` payload and 3,072-bit authority's RSA-PSS/SHA-256 signature with a 32-byte salt. The desktop's existing machine/CNG binding, release gate and license location remain unchanged:

```text
%LOCALAPPDATA%\Nawa\Licensing\<authority-id>\activation.nawa-license
```

Approvals cover one PC and Windows account. Another account, TPM reset, Windows reinstall or lost device key can require a new request. Copying an approval does not supply that device key. Offline administration has no instant remote revocation; use suitable expiry and renewal when needed.

Automated administrator tests use synthetic authorities, synthetic device keys and a test protection adapter. They cover existing verifier compatibility, signatures/tampering, software opt-in, expiry, encrypted backups, mismatched-authority rejection, preservation of existing files and clearing of plaintext buffers. They do not read a real administrator store or issue production approvals. Current-user DPAPI, Windows folder ACLs and the real administrator workflow still need confirmation on the intended Windows machine.

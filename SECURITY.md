# Trust, data and safe evaluation

This application can send input and transfer sensitive content. Evaluate on authorized devices with non-sensitive samples. Check hashes against a trusted record before launching an unsigned build. A matching checksum detects a changed download. It cannot independently authenticate a compromised distribution channel.

## Mac distribution

The [Mac 236 app](docs/MAC.md) is ad-hoc signed. The signature seals its contents without an Apple-verified publisher. It passed strict integrity checks and failed default distribution assessment. Confirm the expected hash through a trusted channel. Use only authorized devices where local policy permits this kind of app. Never disable Gatekeeper, strip quarantine, grant unrelated permissions or override a malware or damage warning. Require Developer ID signing and notarization for environments that need those assurances.

## Boundaries

- **Network.** Use a trusted local network. The Host selects eligible physical Ethernet or Wi-Fi IPv4 bindings and checks private profile, effective firewall policy and peer route. Windows, Mac and enabled mobile control have separate endpoints. Enrollment and files can use temporary ports. No Internet exposure, public forwarding, tunnel or firewall bypass is part of setup. Network eligibility does not establish identity.
- **Pairing.** The manual DB1 credential combines a random secret and Host certificate fingerprint. Core `Transport.cs` and `Protocol.cs` use TLS 1.2/1.3, a pinned certificate fingerprint and role-specific HMAC-SHA256 proofs over fresh challenges. Framing and ordered sequence validation apply to the live peer. Treat the full code as a credential. A copy can impersonate the pairing. QR enrollment uses a short-lived invitation and an explicit approval. Never grant access based on a label or address.
- **File access.** Each eligible authenticated session needs a separate grant. Remembered approval is opt-in and bound to the pairing credential, not a hardware attestation. Identity change, removal or revocation invalidates the corresponding approval. New sessions get fresh authority. Per-operation checks, cancellation and retirement fences prevent using a retired grant as permanent access. LAN observation refresh is scheduled at 15 seconds with a 30-second maximum age and network change handling. External policy and an application commit cannot be atomic. A revoke cannot recall a file already copied.
- **Input.** The Host's 650 ms broker health lease, 250 ms input freshness checks and the 1,500 ms peer silence threshold address different failures. Expired eligible motion and scrolling may be discarded. A late key or button transition can make held state ambiguous. Cleanup and session retirement remain necessary. Never replay old work on a new route, increase deadlines as a fix, fake progress, disable authentication or force rearm. Released authority must be reestablished safely.
- **Desktop and content.** Respect secure desktops, integrity levels, locked and inactive sessions, local controls and macOS permission prompts. Clipboard and focus guards limit paste misdirection. They cannot control destination behavior. Clear only material you own and have reviewed.

## Where data lives

| Location | Contents and handling |
|---|---|
| Windows `%LOCALAPPDATA%\DeskBridge22\settings.dpapi` | Per-user protected serialized settings, pairing, certificate material, remembered approvals and map. Never copy between PCs. |
| Windows profile collection directories | Protected image blobs, collection, deletion journal and delivery receipts. Sensitive even when protected. |
| `shared-files-v1\pool.db` under the Host profile | SQLite nodes, chunks, incomplete work and maintenance state. Protect as private file content. Do not assume database encryption. Copy the whole closed profile for backup. |
| `flight-v1` and `diagnostic-exports` under that profile | Bounded operational metadata and separately generated exports. Process, timing and device metadata can still be sensitive. Never publish raw logs, crash dumps or recordings. |
| Windows startup and runtime | Current-user Run entry `DeskBridge22` if enabled. Supervisor records process identity separately from pairing. Keep ledger and profile intact. |
| macOS | Account Keychain service `DeskBridgeMac2` and `~/Library/Application Support/DeskBridgeMac2`. Match app and account. |
| Android | App-private no-backup `mobile-pairing.enc` with Android Keystore protection. Document access follows picker grants. Independently saved downloads remain with their selected provider. |

For suspected exposure stop sharing, revoke affected access and use the corresponding pairing controls with the owner. Do not post secrets, diagnostics or proofs in issues. Do not post personal data publicly or assume a private support channel is available. A sensitive snapshot needs separate explicit authorization.

## Scope and updates

DeskBridge is provided as-is. Authenticated local connections still accept network traffic and can control input or exchange sensitive content. DeskBridge has no formal security certification. Undiscovered defects are possible. There is no guaranteed response time, monitoring, patch schedule or support commitment. Verify the download and evaluate the risks before granting remote control. The [MIT license](LICENSE) permits redistribution of project material. It does not authorize connecting to someone else's devices.

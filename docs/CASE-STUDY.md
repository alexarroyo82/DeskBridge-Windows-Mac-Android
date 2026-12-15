# A connected window is a weak acceptance test

**Product and QA case study · Windows RC9–RC14**

DeskBridge started with a personal problem. Working across a Windows PC, a Surface and a Mac meant switching input devices and moving material between applications. The owner wanted the desk to behave like one arrangement, with a phone available as a controller and a deliberate way to transfer files. Everyday use exposed problems a scripted connection test could miss.

A later effort prepared that application for professional AI Analyst and QA evaluation. It included UI work, documentation, source provenance, release isolation, negative tests, independent review and further real-device acceptance. This repository starts with a curated release import. The private development repository, trial builds, failed runs and audit remain separate. The short IDs below identify retained engineering history, not commits to fetch from this snapshot.

## Who did what

- **The owner** conceived the product, specified expected behavior and chose constraints for trust, permissions, recovery and usability. The owner directed Codex work, challenged diagnoses, commissioned a separate Claude Code review, tested Windows, Mac and Android workflows, supplied recordings, screenshots, diagnostics and repeatable observations, and made the go, hold and rollback decisions. The owner also set the audience, distribution limits and documentation requirements for this review.
- **AI coding tools** implemented much of the source and test code under that direction. Codex assisted with source tracing, experiments, corrections, evidence reconciliation and release materials. Claude Code independently reviewed a frozen RC8 snapshot. The review generated hypotheses and recommendations. The implementation team checked them against source and controls before changing behavior.
- **Evidence discipline** meant preserving contradictory results and narrowing each claim. A scripted pass establishes the exercised condition. An owner's observation establishes behavior on that setup. Neither alone identifies every underlying cause.

## Timeline and decisions

| Stage | Observation | Engineering decision |
|---|---|---|
| Multi-device use, 2.0–2.2 | Mobile integration coincided with serious historical hangs. Later recoverable stops left Windows usable. | Keep hang, incomplete process exit and recoverable input expiry separate. Introduce independent input ownership, supervision, bounded diagnostics and verified process exit. |
| Host-local input, 2.2–2.3 | Repeated local native submissions lasted about 300 ms. Remote scrolling felt better. A button release could age out behind a single press. | The owner rejected longer leases and a wheel workaround delivering only 6/90 modeled steps. An owner-run A–B–B–A comparison reproduced stalls on the hook owner. Both independent-pump blocks stayed below 0.6 ms per call and the receiver got all 80 expected events across the trial. Retain ordered wheel work and broker authority. The button path remains a separate risk. |
| Files and enrollment, 2.3–2.4 | Reconnection made the owner repeatedly approve files. A stale process identity also blocked a later startup after PID reuse. | Remember explicit file approval per authenticated pairing, while issuing fresh grants. The owner accepted possession of that credential as the trust boundary. Require identity evidence before treating an old process as obsolete. |
| Portfolio preparation | The owner asked for clear roles, a matching monitor map, recoverable paste batches and presentable QA. Large canceled uploads could block another transfer. | Preserve Host authority and focus checks. Detach canceled uploads before bounded background reclamation. Retain the historical timeout evidence. |
| RC4–RC8 | Owner video showed the Surface UI flashing during screenshot work. Window transitions interrupted control despite earlier lifecycle passes. | Separate redraw, watchdog, transport and route symptoms. Test native window messages, fresh traffic and stateful releases. Use a frozen independent review before changing expiration policy. |
| RC9 · `e36a39b` | Claude CF-01/02/04 found a stale motion sample could stop every peer and tests expected that behavior. A matched RC8 control confirmed it. | Discard eligible late motion and wheel, reestablish the movement anchor, preserve fail-safe treatment of late state changes. Add context for expiry (CF-15). RC9 became the physical fallback. |

## Case 1 • A more restrictive edge check broke ordinary movement

**Requirement.** A pointer must travel across two physical Host monitors and enter a Surface to the left or a Mac above without switching at an internal seam.

**Regression.** RC10 (`f8a6b40`) required the sampled point to fall on the owning monitor. RC11 (`72fbd27`) retained this check and separately fixed stale Surface routes on geometry changes. Automated scenarios passed. The owner reported successful Surface entry only about once in 50 attempts, rejected RC11 and restored RC9. Recorder evidence included successful authentication and some entries. It did not show the rejected coordinates or establish a separate Mac defect.

**Reproduction.** A pointer sampled at x = 9 and then x = −12 can cross x = 0 without ever landing on its last pixel. Testing only exact edge positions missed the regression. Simply accepting every point beyond the edge would admit another monitor's points.

**Correction.** RC12 (`dd21ff8`) checked the intersection of the movement segment with the portal span, starting on the owning monitor. A real physical neighbor still takes precedence. The owner confirmed normal Surface entry returned. The earlier geometry and file-window fixes stayed in place.

## Case 2 • A healthy network could still leave input unusable

The owner distinguished physical wake-up from session continuity and supplied the exact Surface heartbeat-loss message. The requirement became measurable. Keep the original peer, deliver new wheel events, preserve key and button ordering and release state **during** minimize. A reconnect after touching the display would fail acceptance.

Controlled comparisons ran real WinForms processes on an inactive desktop with authenticated loopback traffic. The fixture deliberately held a real minimize callback for about two seconds. Input came from synthetic adapters. This exposed the dependency without proving what caused the original physical delay.

| Stage | Discriminating observation | Decision |
|---|---|---|
| RC12 control | A 1,969 ms callback coincided with 1,944 ms receive age. The Client timed out and replaced the peer. | The reader had waited behind UI dispatch. Keep reading and validating frames independently. |
| RC13 · `18cc3d6`, `452e118` | Receive age was only 28 ms when a key reached 1,948 ms. The Client correctly retired stale input despite healthy heartbeats. | An ordered consumer still waited for the window. Measuring the wire alone missed input starvation. |
| RC14 · `842eb44`, `2c7ebb3`, `7f3edea` | In the unified run the receiver handled 30 and 62 wheels during two blocked minimize callbacks, including keys and button transitions in the second. The original peer and route survived. | Deliver eligible input on the ordered receiver and defer passive collection and layout rendering. Preserve command barriers, freshness and cleanup. |

**Owner outcome.** The owner subsequently ran the same RC14 Windows executable in both roles and reported initial physical acceptance. The window-management interruption appears resolved on that setup. This does not certify arbitrary UI stalls, every destination or long-duration stability.

## Why the exceptions matter

A three-device run passed 39/39, then 35/39. In a focused reproduction, sharing a UI pump across simulated machines delayed the next route entry to 371 ms after interrupted Mac paste. It correctly expired and invalidated a pending probe. Independent pumps reduced entry to 29 ms. This explains a reproduced sequence. The original repeat's first cause remains unproven.

RC10 also produced a separate Host watchdog failure during Shared Files resizing. Thirty requests drove 74 column updates and an observed 1,000 ms UI poll gap. RC11 coalesced layout work. The Client heartbeat experiment isolated a different mechanism. Treating them as the same incident would have obscured the correction.

[Evidence and provenance](RELEASE.md) · [Execution paths](ARCHITECTURE.md) · [Remaining limits](LIMITS.md)

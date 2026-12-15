# A connected window is a weak acceptance test

**Product and QA case study · November 5 through December 14, 2026**

A personal Windows utility grew into a three-desktop workflow with a phone controller. The owner set the acceptance criteria and repeatedly tested new builds on the actual desk. The [chronology and evidence key](HISTORY.md) trace that work before the portfolio import.

## Who did what

- **The owner** conceived the product, specified expected behavior and chose constraints for trust, permissions, recovery and usability. The owner directed Codex work, challenged diagnoses, commissioned a separate Claude Code review, tested Windows, Mac and Android workflows, supplied recordings, screenshots, diagnostics and repeatable observations, and made the go, hold and rollback decisions. The owner also set the audience, distribution limits and documentation requirements for this review.
- **AI coding tools** implemented much of the source and test code under that direction. Codex assisted with source tracing, experiments, corrections, evidence reconciliation and release materials. Claude Code independently reviewed a frozen RC8 snapshot. The review generated hypotheses and recommendations. The implementation team checked them against source and controls before changing behavior.
- **Evidence discipline** meant preserving contradictory results and narrowing each claim. A scripted pass establishes the exercised condition. An owner's observation establishes behavior on that setup. Neither alone identifies every underlying cause.

## A real desk set the acceptance criteria

On November 5 the owner asked for two Windows machines to share physical input. A keyboard should follow the pointer, a lost route should release held input and the clipboard should work in both directions. Those choices made the first useful test concrete. Move off the main PC, type on the Surface, return and check that each computer still handles its own keys correctly. The owner kept the project local. The private portfolio came more than a month later.

By the next morning core sharing was working. The owner requested image clipboard support and better layout at Surface scaling, tried them, then asked to use familiar mouse shortcuts. A failing capture supplied a useful clue. The reported combined raster-operation value was invalid at the managed API boundary. The next working build became a comparison point when a more ambitious change broke clipboard behavior.

### Counting a screenshot was the wrong finish line

The owner wanted to gather several images and paste them in order. In 1.3 the count advanced without the expected paste. A follow-up also disrupted ordinary clipboard use. The owner named 1.2.1 as a working control and required both paths to survive. Once basic delivery worked the questions shifted to what the tray showed, what should clear and what happens when focus moves. Later, this became an explicit distinction between a reserved image, a dispatched command and the content visible in another application. Only the person looking at the document can settle the last question. Resume preserves that decision.

### Hardware changed both scope and implementation

The owner narrowed a broad Mac estimate to the actual need, one Apple Silicon computer above the desk with multiple local accounts. A successful native test still left a pairing dialog that could not be used properly. A subsequent compiler error came back from the owner too. Those outcomes explain why this publication treats a Swift source tree, a locally signed bundle and a usable Mac installation as separate evidence.

The phone was a way to work away from the physical mouse. The owner tested the strip, dictated text and tried page controls on long content. A technically correct full page moved farther than desired. That judgment led to adjustable navigation. Later the owner emphasized that daily input consisted largely of flicks, scrolling and occasional taps. A clipboard-heavy test could find real bugs while missing that workload entirely.

### Keeping a session alive could still be failure

The owner separated Windows remaining usable from DeskBridge freezing, and a hard hang from a recoverable sharing stop. That prevented successful supervisor tests from ending the investigation. With the recorder in place, a single slow local press could leave an expired release behind it. The owner declined automatic rearm when button ownership was uncertain. A wheel experiment preserved availability while delivering only six of ninety intended commands. The owner rejected that outcome too. The later native comparison measured receiver delivery as well as elapsed time.

An apparent file-access bug showed the same need to follow causality. A global input stop could retire two healthy desktop sessions and their file grants. The owner wanted convenience after legitimate reauthentication, while preserving security boundaries. The resulting design remembers a decision for possession of a pairing credential and issues new grants after eligible reconnects. A copied credential is a real limitation. QR pairing never substitutes for file approval.

### Turning experience into reviewable evidence

For AI Analyst and QA review the owner wanted another person to evaluate the decisions. That required preserving failed controls, briefing an independent reviewer against frozen inputs and making setup and support possible without private conversation history. Claude's review challenged what the tests called success. Codex checked the proposed policy against the old behavior. The resulting tests distinguish safe disposal of late motion from a state transition that cannot safely be replayed. The [dated development record](HISTORY.md) connects those decisions to the original Windows builds and every portfolio candidate.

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

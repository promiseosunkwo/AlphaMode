# Phase 3 result transaction contract

| Command | Acquire in this order |
| --- | --- |
| DirectEntry played submission and score correction | Tournament, game, player rows in ascending application Guid order |
| Championship played submission and score correction | Tournament, game, player rows in ascending application Guid order |
| DirectEntry forfeit | Tournament |
| Qualification and championship bracket administration, including publication, disputes, forfeits and confirmation | Tournament |
| Standalone rating replay | Game only |

Tournament commands share the existing `AlphaMode:TournamentRegistration` resource. The game ID is read for routing and revalidated under the tournament lock. Player IDs are loaded after the game lock is held. Acquire both player row locks before loading tracked players or changing scores, career counters or ratings. Qualification commands keep their existing isolation and write paths. DirectEntry result commands retain Serializable isolation.

The result coordinator owns the transaction. The command uses its scoped context and never opens another transaction. Retry recognized deadlocks and lock timeouts with a fresh scope and bounded attempts. Do not retry an ambiguous commit. Championship clients can retry an identical committed request and receive the stored outcome.

SQL Server sequences are not transactional. A rolled-back allocation can leave a gap. Duplicate committed requests, administrative outcomes and rejected eligibility checks must not allocate a sequence.

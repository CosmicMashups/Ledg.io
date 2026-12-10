# Hosting under a near-zero budget, and Supabase backend vs custom backend (2026-12-09)
Evidence: web research on the access date (vendor pages, some third-party), plus POC-1..6 results. Prices and free tiers change; re-verify before committing. Items marked (unverified) were not confirmed on an official page.

## 1. Free / cheap options (what the sources say)
| Option | Free allowance | Catch for a ledger |
|---|---|---|
| Supabase Free | 2 active projects, 500 MB each | **Pauses after 1 week of inactivity; no automatic backups.** Pro from $25/month: daily backups kept 7 days, never paused; **PITR is a paid add-on (about $100/month for 7 days)**. |
| Neon Free | 100 projects, 1 GB and 100 CU-hours each, scale to zero after 5 min | Writes fail past 1 GB; compute suspends at the cap (no overage billing); restore history only 6 h / 1 GB. Paid: usage-based, no minimum (Launch $0.106/CU-hour, storage $0.35/GB-month, PITR to 7 days billed $0.20/GB-month). Not tested against our POCs. |
| Google Cloud Run | per billing account per month: 2M requests, 180,000 vCPU-s, 360,000 GB-s (request-based) | Needs a billing account (card). No end date but changeable with 30 days notice. **An always-on worker is not free** (continuous 1 vCPU is about 2.6M vCPU-s/month); commercial-use terms and Cloud Scheduler free allowance (unverified). |
| Render Free | 750 instance-hours/month web service | Spins down after 15 min idle (about 1 min wake); **no free background worker**; free Postgres expires after 30 days; always-on from $7/month. |
| Oracle Always Free | Ampere A1 allowance reported halved to about 2 OCPU/12 GB in June 2026 (docs conflict) | **Idle instances can be reclaimed** (95th-percentile CPU under 20% over 7 days): a quiet ledger server is exactly that. Commercial terms (unverified). |
| Fly.io / Railway | no standing free tier reported for Fly (sources conflict); Railway (unverified) | skip unless re-checked on official pages |
| Vercel Hobby | see POC-6 | non-commercial only; 5 CPU-hours/month for daemons; cron once a day |

## 2. Supabase backend functionality vs a custom backend
It is **not** the only better choice. The decision splits into three separate parts: database host, API layer, worker.
- **Database host:** managed PostgreSQL is needed either way (Supabase or another such as Neon). The ledger rules already live in the database (POC-1), so the backend can stay thin.
- **API layer:** Supabase's Data API (PostgREST) plus RPC could expose `gl.post_journal` directly. Costs: the database becomes the public API surface, so the POC-2 hazards (default function EXECUTE, default grants on existing projects, RLS gaps) become security-critical; multi-statement logic must live in database functions; business logic is testable only in SQL.
- **Worker:** the part Supabase cannot replace. Edge Functions are TypeScript/Deno, 256 MB, **2 s CPU**, 150 s (Free) / 400 s (Pro) wall clock: no C#, no long-running inbox/outbox processing (POC-4), no snapshot-diff adapters over the shared Expens.io/HRIS database (POC-5). A compute host is needed anyway, so avoiding a backend saves little.
- **Fit with the stated preference:** a proper backend is justified by integrations, imports/exports, reports, document handling and policy logic, not by the ledger invariants.

## 3. Recommendation
1. **Keep the custom ASP.NET Core backend** (modular monolith, one API+worker process) over plain PostgreSQL; treat the database host as replaceable. Re-verify ADR-007 per host (POC-2 was Supabase-specific).
2. **Phase 0 (now, $0):** local Docker Postgres + free Supabase/Neon dev project; API/worker local; SPA on a free static host.
3. **Worker on a free tier:** the POC-4 design tolerates crashes, so a request-driven worker (a scheduled call every minute that drains the inbox) can run on Cloud Run's free request allowance without an always-on process; verify Scheduler pricing.
4. **Before any real customer's books:** the database is the non-negotiable cost (backups with point-in-time recovery). Free tiers on Supabase and Neon do not meet that. Cheapest credible: a paid Neon (usage-based, no minimum) or Supabase Pro ($25/month) per customer deployment, priced into the customer fee (ADR-030).
5. A $0 pilot on the owner's own company data is possible only with self-run Postgres plus encrypted nightly dumps copied off-site; accept and document the risk.

## 4. Update: real users from day one (owner's startup co-members + one client already on Expens.io Business and HRIS)
Local-only is out, and free tiers are out for production (client data is a commercial, contractual liability; Supabase Free pauses and has no automatic backups). The minimum credible production, using only figures found above (re-verify):
| Piece | Choice | Approx. cost |
|---|---|---|
| Database | Supabase Pro per deployment, region Singapore (ap-southeast-1; permanent once chosen) | from $25/month (daily backups, 7 days). PITR add-on is about $100/month: defer, compensate with an encrypted nightly off-site dump and source replay |
| API + worker | ONE ASP.NET Core container (API and worker in one process), always on, e.g. Render paid web service (Singapore listed; from $7/month for 0.5 CPU/512 MB, $25 for 1 CPU/2 GB; the 512 MB size may be too small for .NET, measure) | $7-25/month |
| Frontend | Serve the built SPA from the same container (no separate host, no CORS, no extra cost) | $0 |
| Domain/TLS | own domain; TLS from the host | domain only |
Rough total per deployment: $32-50/month. Two deployments (own startup, client) about double (see decision below).
Not verified: Render IPv6 outbound and commercial terms of its entry workspace tier; Render container RAM adequacy for .NET.

### Reading the client's existing Expens.io + HRIS database
- It is one Supabase database shared by both apps (POC-5). Ledg connects read-only via a versioned view schema (ADR-030). Supabase direct connections are IPv6 unless the IPv4 add-on is bought, and the host's IPv6 egress is unverified: use the **shared pooler (IPv4)** in session mode for the snapshot-diff reader.
- Creating the read-only role and view schema is a change to the client's production database: needs the client's agreement and a reviewed, reversible migration applied by whoever administers it. Their plan tier and connection limit are unknown (free projects allow 60 connections in POC-2's observation); the reader must use one or two connections.
- The ledger itself stays in Ledg's own database project, never inside theirs.

### Decision needed
Separate deployment (database + container) for the client and for the startup, or one deployment with both as legal entities? POC-2 proved entity isolation by composite keys and roles, but one shared database means one security boundary and one backup for two organisations. Separate deployments cost about double and match ADR-030/DEC-003.

## 5. Update: owner reports Expens.io Business runs fine in production on Supabase Free
Accepted as evidence that a Free project is operable for a small live workload (a daily-used project is not paused by the 1-week inactivity rule). It does not remove the other Free-tier risks, which are independent of "works fine":
- **No automatic backups on Free** (manual via CLI). A $0 mitigation is an automated nightly dump kept off-site, plus a **tested restore**. RPO becomes up to 24 h; no point-in-time recovery; no SLA/support (not stated either way on the pages read).
- **Size:** 500 MB per project. POC-3 measured about 440 bytes per line all-in (4.4 GB for 10M lines incl. journals and indexes), so 500 MB holds roughly 1.1M lines: about 4.5 years for one entity at the seed assumption of 20k lines/month, about 1.5 years for three. Documents must live in Storage, not the database. Watch the limit: writes fail when it is exceeded.
- **Limits:** 2 active free projects per account; 60 connections observed in POC-2; a pause if the project sits idle for a week (a holiday); region fixed once chosen.
- **Terms:** commercial use of Supabase Free was not verified on an official page.
- **Compute is still needed** for the C# API and worker: Supabase Free cannot run them (Edge Functions are TypeScript, 2 s CPU). $0 candidates found: Google Cloud Run free allowance (billing account with a card required; scale-to-zero cold starts; worker driven by a scheduled call; commercial terms and Scheduler allowance unverified).
Resulting $0 production pilot is feasible only with: automated nightly off-site dump + restore test, an idle-pause alarm, a size alarm, and a documented upgrade trigger (client books go live, 70% of 500 MB, or the first data-loss scare) to Supabase Pro ($25/month, daily backups).

## 6. Hosting decision aid for the API+worker container (2026-12-09; re-verify prices)
Fixed by earlier decisions: from-scratch ASP.NET Core API+worker in ONE always-on container (serves the SPA too); Supabase per deployment for database/Auth/Storage; separate deployments; users in the Philippines (Singapore region preferred); Docker image deploy; commercial use; SIGTERM-tolerant worker (POC-4).
| Option | Monthly cost per deployment (found) | Ops burden | Verdict |
|---|---|---|---|
| Vercel Pro (container function + Daemon) | $20/seat + usage; a 1 GiB daemon 24/7 is about $15 memory + CPU (worked example in Vercel's guide); API billed separately. About $35+ | low, but two beta products, no durability statement | **Not recommended**: dearest, most uncertain |
| Render paid web service | $7 (0.5 CPU/512 MB) or $25 (1 CPU/2 GB); fixed, never sleeps; Singapore listed | low | **Recommended default** (predictable bill); RAM size to be measured |
| Fly.io Machine | shared-cpu-1x 512 MB $3.69 in cheapest regions; **1 GB in Singapore $8.50** (published); 512 MB Singapore about $4.70 (my extrapolation) | low-medium (CLI deploy) | Cheapest credible PaaS; no free tier; reliability/terms not verified |
| Railway Hobby | $5 minimum then usage (about $20/vCPU + $10/GB per month): roughly $5-10 for a small idle service; Singapore not confirmed | low | Possible, usage bills fluctuate |
| DigitalOcean Droplet SGP1 | 1 GiB / 1 vCPU $6 (list price; $4 tier is smaller) | **high**: you patch the OS, Docker, TLS, firewall, monitoring, deploy script | Best raw value, worst for a solo developer on accounting data |
| Google Cloud Run | request-based scale-to-zero fits the free allowance; **always-on (instance-based) about $44-49/month** (rates found: $0.000018/vCPU-s, $0.000002/GiB-s, us-central1) | medium | Only if the worker becomes trigger-driven; card required |
| Hetzner Singapore | prices rose 15 June 2026; new cloud orders reported restricted/limited capacity | high | Skip for now |
| Oracle Always Free | allowance reportedly halved; idle reclamation | high | Skip |
Per deployment, example totals: pilot (Supabase Free + Render $7) about $7/month; hardened (Supabase Pro $25 + Render $25) about $50/month; two deployments double that.
Before choosing the instance size: measure the real container (memory with a GC cap, CPU while draining the inbox); the POCs did not measure it.
Verification still needed on the chosen host: commercial-use terms, IPv4 egress to the Supabase shared pooler, graceful SIGTERM handling, log retention, Singapore region availability.

### Correction and notes (2026-12-09)
- Render's workspace fee is separate from compute: Hobby workspace $0, Pro workspace $25/month plus compute (per Render's pricing page as found). Section 6's Render figures ($7 or $25) are the instance price only. If commercial use requires the Pro workspace (not verified), add $25/month per workspace; services for both deployments could sit in one workspace, or each in its own.
- Vercel for dev/test plus Render for production: technically possible but not recommended. Vercel Hobby is non-commercial (a startup building a product for profit is likely "commercial"), and Vercel's container function scales to zero and cannot keep a worker running, so a Vercel environment would exercise a different runtime model from production (the exact kind of difference POC-4/POC-6 flagged). Prefer the same container image on every environment: local Docker for development, a Render service for staging, Render for production.
- Supabase Data API/RPC as the initial backend: not recommended; duplication is real above the database layer (validation, authorisation, workflow, mapping, reports), while ledger invariants already live once, in SQL. Rule: invariants in the database, policy/workflow/mapping/validation/authorisation in C#, never both.

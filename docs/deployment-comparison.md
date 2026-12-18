# PayLink — Deployment Options Comparison

This one-page comparison evaluates PayLink's current **Local Docker Compose** deployment against two cloud alternatives — a **Cloud Virtual Machine** (e.g., Azure VM / AWS EC2) and a **Managed Container Service** (e.g., Azure Container Apps / AWS ECS Fargate) — across **cost**, **scaling**, and **operational risk**.

## Comparison Matrix

| Dimension | Option 1: Local Docker Compose *(Current)* | Option 2: Cloud VM *(e.g., AWS EC2 / Azure VM + Managed MySQL)* | Option 3: Managed Container Service *(e.g., AWS ECS Fargate / Azure Container Apps + Managed RDS & Amazon MQ)* |
| :--- | :--- | :--- | :--- |
| **Estimated Monthly Cost** | **\$0 / month** (runs on team laptop via Docker Desktop + self-hosted GitHub runner). | **~\$65–\$120 / month** (1× `t3.medium` / `B2s` VM ~\$35 + managed MySQL `db.t3.small` ~\$35–\$60 + backups/egress). | **~\$180–\$350 / month** (Fargate/ACA vCPU+RAM for API + 2 workers ~\$90 + Multi-AZ Managed MySQL ~\$80 + Managed RabbitMQ/MQ ~\$50–\$120). |
| **Scaling Capability** | **None / Single-host only.** Bounded by one laptop's CPU/RAM; cannot scale across availability zones. | **Vertical scaling** (resize VM with brief downtime) or manual multi-VM setup behind a load balancer. | **Automatic horizontal scaling** per service: scale `api` on HTTP RPS (100+ req/s) and `notifications-worker` on RabbitMQ queue depth independently, with zero-downtime rolling deploys. |
| **Availability & Uptime** | **Low.** Stops when the laptop sleeps, loses Wi-Fi, or reboots; single point of failure. | **Moderate (~99.5%).** Single VM is a single point of failure unless paired with an Auto Scaling Group + Load Balancer. | **High (~99.95%+).** Multi-AZ replicas, automated container restarts, built-in health probes (`/health/ready`), and managed DB failover. |
| **Security & Operations Risk** | **High for production, low for academic demo.** Local secrets, no TLS termination, manual OS/Docker patching, manual rollback via `scripts/rollback-local.ps1`. | **Medium.** Team must patch the Linux OS, configure firewalls/HTTPS (Nginx/Certbot), rotate secrets, and monitor disk/memory. | **Low.** Provider patches underlying hosts, integrates IAM/Key Vault/Secrets Manager, enforces TLS, and provides native blue/green or canary rollback. |
| **CI/CD & Rollback Effort** | GitHub Actions pushes to a self-hosted runner running `scripts/deploy-local.ps1`; rolls back via `:previous` local image tag. | GitHub Actions SSH/SSM deploys `docker compose pull && up -d` or container images from GHCR. | GitHub Actions pushes images to GHCR/ECR/ACR and triggers declarative rolling updates with automatic rollback on failed `/health/ready`. |

## Recommendation

- **For this semester / Phase 2:** **Local Docker Compose** is the right fit — \$0 cost, reproducible in two commands (`git clone` + `docker compose up --build`), and validates the full multi-container architecture (API, MySQL, RabbitMQ, 2 workers, 3 mock billers).
- **For an early production pilot (small user base):** **Cloud VM + Managed MySQL** offers predictable low cost while offloading database backups and replication.
- **For full Egyptian bill-payment scale (busiest billing days, 100+ payments/sec sustained):** **Managed Container Service (ECS Fargate / Azure Container Apps) + Managed MySQL + Managed RabbitMQ** is strongly recommended because `api` and `notifications-worker` can autoscale independently during peak billing hours while minimizing operational and compliance risk.

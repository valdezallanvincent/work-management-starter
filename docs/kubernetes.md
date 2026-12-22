# Kubernetes

The manifests in `k8s/` use Kustomize, which is built into `kubectl`.

| Path | Contents |
| --- | --- |
| `k8s/base` | API and web Deployments, Services, configuration, network policy |
| `k8s/overlays/local` | Adds SQL Server, Redis and demo data, for one laptop cluster |
| `k8s/overlays/production` | Adds an Ingress, autoscaling and disruption budgets; expects managed SQL Server and Redis |

Use Docker Compose for day-to-day development; it is quicker and does the same job. Kubernetes is
worth it when you need rolling updates, several instances or a platform that already runs on it.

## Local cluster

Needs a cluster with about 4 GB of memory free. Build the images:

```bash
docker build -f src/Starter.Api/Dockerfile -t starter-api:local .
```

```bash
docker build -t starter-web:local client
```

Docker Desktop can use them straight away. Other clusters need them loaded, for example:

```bash
kind load docker-image starter-api:local starter-web:local
```

Copy the secrets file and replace every value:

```bash
cp k8s/overlays/local/secrets.env.example k8s/overlays/local/secrets.env
```

Deploy, wait, and open a port:

```bash
kubectl apply -k k8s/overlays/local
```

```bash
kubectl -n starter rollout status deployment/api --timeout=300s
```

```bash
kubectl -n starter port-forward service/web 8080:80
```

Then open http://localhost:8080. To remove everything, including the database:

```bash
kubectl delete namespace starter
```

## Production overlay

This is a starting point, not a finished deployment. CI validates it against a cluster's API, but
it has not been run in production. In `k8s/overlays/production`, set the image registry and
version, the host name and the TLS secret. Then create the secret the API reads:

```bash
kubectl -n starter create secret generic starter-secrets \
  --from-literal=ConnectionStrings__Database="<sql connection string>" \
  --from-literal=ConnectionStrings__Redis="<redis connection string>" \
  --from-literal=Jwt__SigningKey="<32 or more random characters>"
```

A real setup should sync these from a vault, for example Azure Key Vault through the Secrets Store
CSI driver or External Secrets. Autoscaling needs the metrics server.

## Choices

**Migrations run in an init container.** Each new API pod runs the image with `--migrate` before it
starts. EF Core takes a database lock, so pods starting together are safe. The catch is that the
application's login needs permission to change the schema, and a migration must work with the
previous version of the code, which still serves traffic during the rollout. Where the runtime
login must be restricted, remove the init container and run the same command as a pipeline step.

**The proxy count matters.** The API reads client IPs from `X-Forwarded-For` for its login limit.
Compose and port-forwarding have one proxy (nginx); an Ingress adds a second.
`ReverseProxy:ForwardLimit` must match, otherwise every user appears to come from the ingress and
one person's failed logins lock out everybody.

**Only the web pods can reach the API.** Because the API trusts that header, a network policy blocks
other pods from calling it directly. The cluster's network plugin has to enforce policies; some
do not by default.

**Readiness and liveness differ.** Readiness includes the database, so a pod stops receiving traffic
when it cannot work. Liveness does not, because restarting pods cannot fix a database.

**Containers are locked down.** They run without root, with a read-only file system and no Linux
capabilities. SQL Server and Redis in the local overlay are the exception.

**No Helm chart.** There are two environments that differ by a few values, which overlays cover
without templating. Helm would make sense for distributing the application to other teams.

## Limits

- Rate limits are counted per pod, so the effective limit grows with the replica count.
- The local SQL Server is a single pod. It is for development only.

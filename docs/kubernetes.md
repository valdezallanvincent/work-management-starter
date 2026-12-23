# Kubernetes

The manifests in `k8s/` use Kustomize, which is built into `kubectl`.

| Path | Contents |
| --- | --- |
| `k8s/base` | API and web Deployments, Services, configuration, network policy |
| `k8s/overlays/local` | Adds SQL Server, Redis and demo data, for one laptop cluster |
| `k8s/components/microservices` | Runs notifications and the assistant as services of their own |
| `k8s/overlays/local-microservices` | The local overlay plus that component and a Service Bus emulator |
| `k8s/overlays/production` | Adds an Ingress, autoscaling and disruption budgets; expects managed SQL Server and Redis |

Use Docker Compose for day-to-day development; it is quicker and does the same job. Kubernetes is
worth it when you need rolling updates, several instances or a platform that already runs on it.

## Local cluster

Needs a cluster with about 4 GB of memory free, and about 10 GB of free disk space, because a cluster
keeps its own copy of every image. In Docker Desktop, turn Kubernetes on in the settings.

Build the images:

```bash
docker build -f src/Dockerfile --target api -t starter-api:local .
```

```bash
docker build -t starter-web:local client
```

Docker Desktop can use them straight away. Other clusters need them loaded, for example:

```bash
kind load docker-image starter-api:local starter-web:local
```

Create the file with the secrets. It fills `k8s/overlays/local/secrets.env` with random values, and leaves
an existing file alone. On Windows:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/new-env.ps1
```

On Linux and macOS:

```bash
sh scripts/new-env.sh
```

Deploy, wait, and open a port:

```bash
kubectl apply -k k8s/overlays/local
```

```bash
kubectl -n starter rollout status deployment --timeout=300s
```

```bash
kubectl -n starter port-forward service/web 8080:80
```

Then open http://localhost:8080 and sign in with one of the demo accounts from the
[README](../README.md#demo-accounts). Their password is `Seed__DefaultPassword` in `secrets.env`.

To remove everything, including the database:

```bash
kubectl delete namespace starter
```

### After changing the code

Build the image again and restart its deployment:

```bash
kubectl -n starter rollout restart deployment/web
```

Kubernetes in Docker Desktop may go on using the old image, because the name has not changed. Remove the
cluster's copy first:

```bash
docker exec desktop-control-plane crictl rmi docker.io/library/starter-web:local
```

### AI features

They are off. With Ollama and its models running on your computer, see [assistant.md](assistant.md), turn
them on with:

```bash
kubectl -n starter set env deployment/api Ai__Enabled=true
```

The address `host.docker.internal` works in Docker Desktop. For other clusters, change `Ai__Endpoint` in
the overlay.

## Microservices version

[microservices.md](microservices.md) explains what this is. It needs two more images:

```bash
docker build -f src/Dockerfile --target notifications -t starter-notifications:local .
```

```bash
docker build -f src/Dockerfile --target assistant -t starter-assistant:local .
```

```bash
kubectl apply -k k8s/overlays/local-microservices
```

Wait and open a port as above. For AI, both the API and the assistant need the setting:

```bash
kubectl -n starter set env deployment/api deployment/assistant Ai__Enabled=true
```

You can apply this over the running normal version. SQL Server restarts once, so the application is away
for about half a minute. Then wait until `kubectl -n starter get pods` no longer shows a pod as `Terminating`.
Until the old API is gone, it still handles some of the events itself, and the new service never hears of them.

The way back is to delete the namespace and apply `k8s/overlays/local`, because `kubectl apply` does not
remove what the other overlay no longer contains.

## Production overlay

This is a starting point, not a finished deployment. CI validates it against a cluster's API, but
it has not been run in production. In `k8s/overlays/production`, set the image registry and
version, the host name and the TLS secret. Then create the secret the API reads:

```bash
kubectl -n starter create secret generic starter-secrets --from-literal=ConnectionStrings__Database="<sql connection string>" --from-literal=ConnectionStrings__Redis="<redis connection string>" --from-literal=Jwt__PrivateKey="<private key>"
```

[authentication.md](authentication.md#signing-key) shows how to make the key. A real setup should sync
these from a vault, for example Azure Key Vault through the Secrets Store CSI driver or External Secrets.
Autoscaling needs the metrics server.

To run the modules as services there as well, add `../../components/microservices` under `components` and
create the secrets `notifications-secrets` and `assistant-secrets`. Each needs `ConnectionStrings__Database` for
its own database, `ConnectionStrings__Redis` for the shared rate limits, and
`Messaging__ServiceBus__ConnectionString`. The API's secret needs the Service Bus connection too.

## Choices

**Migrations run in an init container.** Each new pod runs its image with `--migrate` before it
starts. Pods that start together take turns with a lock in SQL Server. The catch is that the
application's login needs permission to change the schema, and a migration must work with the
previous version of the code, which still serves traffic during the rollout. Where the runtime
login must be restricted, remove the init container and run the same command as a pipeline step.

**The cluster is the load balancer.** nginx sends requests to the Service `api`, and Kubernetes chooses the pod.
New pods get requests as soon as they are ready, and pods are replaced one after the other. That is more than
Docker Compose can do, see [api.md](api.md#several-copies-behind-a-load-balancer).

**A pod that has to stop goes on working for 20 seconds.** Kubernetes tells the pod to stop and changes its
routing at the same time, and a busy cluster can be late with the second. Requests then go to a pod that is
already gone. With a wait of 5 seconds, restarting all three services at once under load lost 7 of 3,731
requests. On that busy laptop, the slowest routing change took about 18 seconds. In a test that held the
routing back for 13 seconds, 5 seconds of waiting lost 5 to 17 of about 22,000 requests, and 20 seconds lost
none. The price is that an update takes a little longer.

**The proxy count matters.** The API reads client IPs from `X-Forwarded-For` for its login limit.
Compose and port-forwarding have one proxy (nginx); an Ingress adds a second.
`ReverseProxy:ForwardLimit` must match, otherwise every user appears to come from the ingress and
one person's failed logins lock out everybody.

**Only the web pods can reach the API.** Because the API trusts that header, a network policy blocks
other pods from calling it directly. The two services are protected in the same way, and may themselves
reach the API to download its public key. The cluster's network plugin has to enforce policies; some
do not by default.

**Services get only their own secrets.** In the microservices version, the API's private key is not in the
pods of the two services.

**Readiness and liveness differ.** Readiness includes the database, so a pod stops receiving traffic
when it cannot work. Liveness does not, because restarting pods cannot fix a database.

**Containers are locked down.** They run without root, with a read-only file system and no Linux
capabilities. SQL Server, Redis and the Service Bus emulator in the local overlays are the exception.

**The microservices version is a component.** A Kustomize component is a set of changes that any overlay can
add. So the difference between the two versions is written down once, for local and production use.

**No Helm chart.** The environments differ by a few values, which overlays cover
without templating. Helm would make sense for distributing the application to other teams.

## Limits

- The local SQL Server and Redis are single pods. They are for development only.
- Docker Desktop's network plugin checks every new connection against the policies, and may use a tenth of one
  CPU for it. Under load, opening a connection took up to half a second instead of a few milliseconds. nginx gives
  up after two seconds. That is the likely reason for one failed sign-in in our tests, next to about 22,000
  requests that worked while the services were being replaced.

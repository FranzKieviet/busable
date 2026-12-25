# Running Busable locally

Everything here runs against the MongoDB container in `docker-compose.yml`, never Atlas.

## Load an agency the way production does, without AWS

In production, `POST /admin/loads` records a queued run in `load_runs` and invokes the dataloader Lambda
asynchronously. Locally, the dataloader image runs in Docker with the Lambda runtime emulator that ships in
its base image, and the API (in Development) posts the same event to it.

1. Start MongoDB and the dataloader (from this folder). Bay Area agencies download from 511.org and need a key:

   ```sh
   export GTFS_511_API_KEY=...            # PowerShell: $env:GTFS_511_API_KEY = "..."
   docker compose --profile loader up -d --build
   ```

   The loader writes to the `busable` database unless you set `MONGO_DATABASE_NAME`.

2. Run the API in Development (the `http` launch profile sets `Dataloader__LocalInvokeUrl`). Point it at the
   local MongoDB:

   ```sh
   cd ../src/api/Busable/Busable
   Mongo__ConnectionString="mongodb://admin:devpassword@localhost:27017/?directConnection=true&authSource=admin" dotnet run --launch-profile http
   ```

   In Development, outside Lambda, every request is signed in as a fake user in the `busable` and
   `busable-admin` groups, so no token is needed locally. Anywhere else, every endpoint except `/health`
   needs a Cognito access token from franzkieviet-infra (see its README), and `admin/*` also needs the
   `busable-admin` group. Outside Development the API refuses to start without `Auth__Issuer` and `Auth__ClientId`.

3. Start a load and poll it:

   ```sh
   curl -X POST http://localhost:5255/admin/loads -H "Content-Type: application/json" -d '{"agency":"ac-transit"}'
   # 202 {"loadId":"20261224_031500_9f2c1a7b","status":"queued",...}
   curl http://localhost:5255/admin/loads/20261224_031500_9f2c1a7b
   ```

   `docker logs -f busable-local-dataloader` shows the loader's output.

## Load the AC Transit copy in the repo, without the API

```sh
cd dataloaders
MONGO_URI="mongodb://admin:devpassword@localhost:27017/?directConnection=true&authSource=admin" python -m transit_dataloader.dataloader
```

This reads `dataloaders/transit_dataloader/data/ac-transit` and swaps it in directly, without a `load_runs` record.

## Calling a deployed API

```sh
TOKEN_URL=$(aws ssm get-parameter --region us-west-2 --name /auth/token-url --query Parameter.Value --output text)
TOKEN=$(curl -s -X POST "$TOKEN_URL" -d grant_type=password \
  --data-urlencode username=you@example.com --data-urlencode 'password=...' | jq -r .access_token)
curl -X POST "$API_URL/admin/loads" -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" -d '{"agency":"ac-transit"}'
```

Use `--region us-east-1` for dev. Your user must be in both `busable` and `busable-admin`.

## Tests

```sh
cd src/api/Busable
dotnet test Busable.slnx     # API auth: signs its own test tokens, needs no AWS or MongoDB
```

```sh
cd dataloaders
pip install -r requirements.txt -r requirements-dev.txt
python -m pytest tests
```

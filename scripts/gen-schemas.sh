#!/usr/bin/env bash
# Regenerates every stack's models from contracts/ and builds them, so a stale use is a compile error.
# Drift check (no CI yet; run before pushing): scripts/gen-schemas.sh && git diff --exit-code
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"

echo '== lint contracts'
(cd "$root/contracts" && npx --yes @redocly/cli@2.88.0 lint)

echo '== TypeScript (committed: SaveApp-UI/libs/shared/models/src/lib/api.generated.ts)'
(cd "$root/SaveApp-UI" && npm run --silent gen:api)

echo '== C# (generated into CollectionsDB/obj on build)'
dotnet build "$root/CollectionsDB" --nologo -v quiet

echo '== Java (generated into SaveAppGateway/build on compile)'
(cd "$root/SaveAppGateway" && ./gradlew --no-daemon -q -Dorg.gradle.jvmargs=-Xmx1536m compileJava)

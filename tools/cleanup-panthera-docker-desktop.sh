#!/usr/bin/env bash
set -euo pipefail

# Exact-scope cleanup for the user's requested Panthera Docker resources.
# This intentionally does not use docker system prune and never touches a
# Colima context.

if [[ "$(docker context show 2>/dev/null || true)" != "desktop-linux" ]]; then
  echo "Refusing cleanup: Docker context is not desktop-linux." >&2
  exit 2
fi

docker_cmd=(docker --context desktop-linux)
docker_os="$(python3 - <<'PY'
import subprocess

try:
    result = subprocess.run(
        ["docker", "--context", "desktop-linux", "info", "--format={{.OperatingSystem}}"],
        check=False,
        capture_output=True,
        text=True,
        timeout=10,
    )
    print(result.stdout.strip())
except (OSError, subprocess.TimeoutExpired):
    print("")
PY
)"
if [[ "$docker_os" != *"Docker Desktop"* ]]; then
  echo "Refusing cleanup: current engine is not Docker Desktop (reported: ${docker_os:-unavailable})." >&2
  exit 2
fi

containers=()
while IFS=$'\t' read -r id name; do
  [[ -n "$id" && "$name" =~ [Pp][Aa][Nn][Tt][Hh][Ee][Rr][Aa] ]] && containers+=("$id")
done < <("${docker_cmd[@]}" ps -a --format '{{.ID}}\t{{.Names}}')

volumes=()
while IFS= read -r name; do
  [[ -n "$name" ]] && volumes+=("$name")
done < <("${docker_cmd[@]}" volume ls --format '{{.Name}}' | awk 'tolower($0) ~ /panthera/')

networks=()
while IFS=$'\t' read -r id name; do
  [[ -n "$id" && "$name" =~ [Pp][Aa][Nn][Tt][Hh][Ee][Rr][Aa] ]] && networks+=("$id")
done < <("${docker_cmd[@]}" network ls --format '{{.ID}}\t{{.Name}}')

images=()
while IFS= read -r id; do
  [[ -n "$id" ]] && images+=("$id")
done < <("${docker_cmd[@]}" image ls --format '{{.ID}}\t{{.Repository}}:{{.Tag}}' | awk -F '\t' 'tolower($2) ~ /panthera/ {print $1}' | sort -u)

printf 'Panthera containers: %s\n' "${#containers[@]}"
printf 'Panthera volumes: %s\n' "${#volumes[@]}"
printf 'Panthera networks: %s\n' "${#networks[@]}"
printf 'Panthera images: %s\n' "${#images[@]}"

if [[ "${PANTHERA_CLEANUP_CONFIRM:-}" != "YES" ]]; then
  echo "Dry run only. Set PANTHERA_CLEANUP_CONFIRM=YES to remove these exact matches." >&2
  exit 0
fi

for id in "${containers[@]-}"; do
  [[ -n "$id" ]] || continue
  "${docker_cmd[@]}" rm --force "$id"
done
for name in "${volumes[@]-}"; do
  [[ -n "$name" ]] || continue
  "${docker_cmd[@]}" volume rm "$name"
done
for id in "${networks[@]-}"; do
  [[ -n "$id" ]] || continue
  "${docker_cmd[@]}" network rm "$id"
done
for id in "${images[@]-}"; do
  [[ -n "$id" ]] || continue
  "${docker_cmd[@]}" image rm "$id"
done

echo "Panthera-only Docker Desktop cleanup completed."

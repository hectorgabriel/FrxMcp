# Docker Deployment

This repository now exposes the MCP server over persistent HTTP. The Docker setup runs the existing binary as a long-lived local service that VS Code connects to through `http://127.0.0.1:3001/mcp`.

## What The Container Assumes

1. The server communicates over Streamable HTTP.
2. The container working directory is `/workspace`.
3. Report templates, JSON payloads, and exported artifacts are provided through a bind mount.
4. Relative tool paths such as `artifacts/frSolicitudViatico_novis.frx` are resolved from `/workspace`.
5. The container listens on port `3001` and serves MCP at `/mcp`.

These assumptions match the current implementation in `WorkspacePathResolver`, which restricts all file access to the process content root.

## Build The Image

The FastReport package source is usually configured in the host NuGet configuration. Build with that configuration mounted as a BuildKit secret:

```bash
docker build \
  --secret id=nuget_config,src="$HOME/.nuget/NuGet/NuGet.Config" \
  -t frx-mcp:dev \
  .
```

If your environment uses a different NuGet config path, replace the `src=` value.

## Run The Server Manually

Mount the workspace into `/workspace` and publish the HTTP port so the MCP client can connect to the server:

```bash
docker run -d --rm \
  --name frx-mcp \
  -p 127.0.0.1:3001:3001 \
  -v "$PWD:/workspace" \
  frx-mcp:dev
```

At runtime:

1. `/app/Acme.FastReport.McpServer` is the server executable.
2. `/workspace` is the content root and allowed file root.
3. MCP is available at `http://127.0.0.1:3001/mcp`.
4. Any relative input or output path must stay inside the mounted workspace.

Example tool paths:

1. Template input: `artifacts/frSolicitudViatico_novis.frx`
2. Export output: `artifacts/output/frSolicitudViatico_novis.pdf`

## MCP Client Configuration

Any MCP client that supports HTTP MCP servers can connect directly once the Docker container is running.

Generic example:

```json
{
  "servers": {
    "frx-mcp": {
      "type": "http",
      "url": "http://127.0.0.1:3001/mcp"
    }
  }
}
```

Start the container with the bind mount shown above so `/workspace` inside Docker matches your repository on the host.

## Runtime Notes

1. The image installs common Linux font packages. If your `.frx` templates depend on other fonts, add them to the runtime image.
2. The current codebase does not perform FastReport license bootstrap. If your deployment requires a license file, key, or config file, inject it through an environment variable, secret mount, or startup configuration before production use.
3. Logs go to stderr/stdout and are visible through `docker logs frx-mcp`.

## Smoke Test Checklist

1. Build the image successfully.
2. Start the container with a port mapping and a workspace bind mount.
3. Confirm the MCP endpoint responds at `http://127.0.0.1:3001/mcp`.
4. Call `inspect_template` using `artifacts/frSolicitudViatico_novis.frx`.
5. Call `export_report` with an output path under the mounted workspace.
6. Verify the exported PDF appears on the host filesystem.

## Why There Is No Compose File

The current HTTP deployment works with a single detached `docker run` command. If you want shared startup automation for a team, Docker Compose is now a good follow-up improvement.
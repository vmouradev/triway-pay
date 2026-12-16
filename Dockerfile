# syntax=docker/dockerfile:1
# ATENCAO: IMAGEM DE LABORATORIO, NAO E IMAGEM DE PRODUCAO (ADR-034).
# A imagem NAO fixa o ambiente: sem ASPNETCORE_ENVIRONMENT o padrao do runtime e Production e o Host recusa
# subir (ProductionGuard, ADR-032) ate existirem adaptadores reais. O docker-compose.lab.yml define Development
# de forma explicita, e so la. Quem rodar a imagem fora do compose nao obtem um Host em modo de desenvolvimento.
# Nao contem segredos: connection string, tokens e senhas entram so em tempo de execucao.
# Dois alvos no mesmo arquivo: "host" e "localpsp" (compartilham restore, publish e a base de runtime).
# Uso: docker build --target host -t triway-pay-host:lab .   (veja docker-compose.lab.yml)

# Bases fixadas por tag@digest (mesmo criterio do docker-compose.vault.yml).
FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:2a660309f71c98a08ed4f643fa97af262918c1ceb692121c05b08ad9b5e36e01 AS manifest
WORKDIR /src
COPY . .
# So os arquivos que definem o grafo de pacotes: a camada de restore so e refeita se eles mudarem.
RUN mkdir /manifest && find . \( -name '*.csproj' -o -name 'packages.lock.json' -o -name 'Directory.Build.props' -o -name 'global.json' -o -name 'nuget.config' \) \
      -not -path '*/bin/*' -not -path '*/obj/*' -not -path './tests/*' -not -path './.git/*' -print0 | tar --null -T - -cf - | tar -xf - -C /manifest

FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:2a660309f71c98a08ed4f643fa97af262918c1ceb692121c05b08ad9b5e36e01 AS build
WORKDIR /src
COPY --from=manifest /manifest/ ./
# Modo travado: falha se um packages.lock.json divergir (sem resolver versoes novas no build).
RUN dotnet restore src/Triway.Pay.Host/Triway.Pay.Host.csproj --locked-mode \
 && dotnet restore tools/Triway.Pay.LocalPsp/Triway.Pay.LocalPsp.csproj --locked-mode
COPY docs/api/openapi.json docs/api/openapi.json
COPY src/ src/
COPY tools/Triway.Pay.LocalPsp/ tools/Triway.Pay.LocalPsp/
RUN dotnet publish src/Triway.Pay.Host/Triway.Pay.Host.csproj -c Release --no-restore -p:UseAppHost=false -p:DebugType=none -o /out/host \
 && dotnet publish tools/Triway.Pay.LocalPsp/Triway.Pay.LocalPsp.csproj -c Release --no-restore -p:UseAppHost=false -p:DebugType=none -o /out/localpsp

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:70aed2775011f119f2f2cca25a498b252db7bd67e6a683fd2b76ac729c21e784 AS runtime
WORKDIR /app
LABEL org.opencontainers.image.title="triway-pay (LAB, NOT FOR PRODUCTION)" \
      org.opencontainers.image.description="Imagem de laboratorio local, sem adaptadores reais (ADR-034)" \
      triway.lab="true"
# 1654 = UID do usuario app da base .NET (numerico, para runAsNonRoot).
USER 1654

FROM runtime AS host
COPY --from=build --chown=app:app /out/host/ ./
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
EXPOSE 8080
# Sem curl na imagem: bash /dev/tcp. Pronto = HTTP 200 em /health/ready.
HEALTHCHECK --interval=10s --timeout=5s --start-period=20s --retries=5 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health/ready HTTP/1.0\\r\\nHost: localhost\\r\\n\\r\\n' >&3 && head -n1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "Triway.Pay.Host.dll"]

FROM runtime AS localpsp
COPY --from=build --chown=app:app /out/localpsp/ ./
# O simulador so sobe em Development (Simulator.cs); o compose define a variavel, a imagem nao.
# O simulador recusa HTTP_PORTS (a imagem base define ASPNETCORE_HTTP_PORTS=8080) e so escuta em 127.0.0.1 (ADR-024):
# "env -u" remove a variavel sem instalar nada. A porta vem de --urls, nunca 0.0.0.0.
HEALTHCHECK NONE
ENTRYPOINT ["env", "-u", "ASPNETCORE_HTTP_PORTS", "dotnet", "Triway.Pay.LocalPsp.dll", "--urls", "http://127.0.0.1:5081"]

# Builds the API and the two optional services. The build context is the repository root:
#   docker build -f src/Dockerfile .                          the API
#   docker build -f src/Dockerfile --target notifications .   one of the services
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Restore in its own layer so package downloads are cached until a project file changes.
COPY Directory.Build.props Directory.Packages.props ./
COPY src/Starter.Contracts/Starter.Contracts.csproj src/Starter.Contracts/
COPY src/Starter.Messaging/Starter.Messaging.csproj src/Starter.Messaging/
COPY src/Starter.ServiceDefaults/Starter.ServiceDefaults.csproj src/Starter.ServiceDefaults/
COPY src/Starter.Notifications/Starter.Notifications.csproj src/Starter.Notifications/
COPY src/Starter.Notifications.Service/Starter.Notifications.Service.csproj src/Starter.Notifications.Service/
COPY src/Starter.Assistant/Starter.Assistant.csproj src/Starter.Assistant/
COPY src/Starter.Assistant.Service/Starter.Assistant.Service.csproj src/Starter.Assistant.Service/
COPY src/Starter.Domain/Starter.Domain.csproj src/Starter.Domain/
COPY src/Starter.Application/Starter.Application.csproj src/Starter.Application/
COPY src/Starter.Infrastructure/Starter.Infrastructure.csproj src/Starter.Infrastructure/
COPY src/Starter.Api/Starter.Api.csproj src/Starter.Api/
RUN dotnet restore src/Starter.Api/Starter.Api.csproj \
 && dotnet restore src/Starter.Notifications.Service/Starter.Notifications.Service.csproj \
 && dotnet restore src/Starter.Assistant.Service/Starter.Assistant.Service.csproj

COPY .editorconfig ./
COPY src/ src/

# One stage per application, so building one image does not compile the others.
FROM build AS publish-api
RUN dotnet publish src/Starter.Api/Starter.Api.csproj -c Release -o /app --no-restore

FROM build AS publish-notifications
RUN dotnet publish src/Starter.Notifications.Service/Starter.Notifications.Service.csproj -c Release -o /app --no-restore

FROM build AS publish-assistant
RUN dotnet publish src/Starter.Assistant.Service/Starter.Assistant.Service.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
# The base image provides a non-root "app" user; nothing here needs root at runtime.
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

FROM runtime AS notifications
COPY --from=publish-notifications /app ./
ENTRYPOINT ["dotnet", "Starter.Notifications.Service.dll"]

FROM runtime AS assistant
COPY --from=publish-assistant /app ./
ENTRYPOINT ["dotnet", "Starter.Assistant.Service.dll"]

# Last, so that a build without --target makes the API.
FROM runtime AS api
COPY --from=publish-api /app ./
ENTRYPOINT ["dotnet", "Starter.Api.dll"]

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG VERSION=0.0.0-local
WORKDIR /src

COPY global.json nuget.config Directory.Build.props Directory.Packages.props ./
COPY BeyondTrust.Lite/BeyondTrust.Lite.csproj BeyondTrust.Lite/
RUN dotnet restore BeyondTrust.Lite/BeyondTrust.Lite.csproj

COPY BeyondTrust.Lite/ BeyondTrust.Lite/
# Framework-dependent and portable: the same output runs on every target platform.
RUN dotnet publish BeyondTrust.Lite/BeyondTrust.Lite.csproj -c Release --no-restore \
      -p:Version=$VERSION -p:UseAppHost=false -o /app/publish \
    && mkdir /data

FROM mcr.microsoft.com/dotnet/aspnet:11.0
ARG VERSION=0.0.0-local
LABEL org.opencontainers.image.title="BeyondTrust Lite" \
      org.opencontainers.image.description="Unofficial local simulator of the BeyondTrust Secrets Safe API, for development and CI only" \
      org.opencontainers.image.source="https://github.com/AlbertoMonteiro/beyondtrust-lite" \
      org.opencontainers.image.licenses="MIT" \
      org.opencontainers.image.version="$VERSION"
WORKDIR /app
COPY --from=build /app/publish .
COPY LICENSE.txt THIRD-PARTY-NOTICES.txt ./
COPY --from=build --chown=$APP_UID:$APP_UID /data /data

# The simulator refuses to start in Production.
ENV ASPNETCORE_ENVIRONMENT=Development \
    Lite__DatabasePath=/data/beyondtrust-lite.db
USER $APP_UID
EXPOSE 8080
VOLUME /data
ENTRYPOINT ["dotnet", "BeyondTrust.Lite.dll"]

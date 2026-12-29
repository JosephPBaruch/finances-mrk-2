FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /build
COPY global.json ./
COPY src/FinanceApp.Api/FinanceApp.Api.csproj src/FinanceApp.Api/
WORKDIR /build/src/FinanceApp.Api
ARG TARGETARCH
RUN echo "linux-musl-$(echo "$TARGETARCH" | sed 's/^amd64$/x64/')" > /build/rid && \
    dotnet restore -r "$(cat /build/rid)"
COPY src/FinanceApp.Api/ ./
RUN dotnet publish -c Release -r "$(cat /build/rid)" --no-self-contained --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS final
RUN apk add --no-cache icu-libs icu-data-full tzdata
WORKDIR /app
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    ASPNETCORE_URLS=http://+:8080 \
    ConnectionStrings__FinanceDatabase="Data Source=/data/finance.db" \
    DataProtection__KeysPath=/data/data-protection-keys
EXPOSE 8080
COPY --from=build --chown=$APP_UID:$APP_UID /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "FinanceApp.Api.dll"]

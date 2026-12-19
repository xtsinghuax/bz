FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Beijiang.Server.csproj ./
RUN dotnet restore Beijiang.Server.csproj
COPY . .
RUN dotnet publish Beijiang.Server.csproj -c Release --no-restore -o /out && dotnet /out/Beijiang.Server.dll --routes

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ ./
ENV BJ_CLOUD=1 PORT=10000
USER $APP_UID
EXPOSE 10000
ENTRYPOINT ["dotnet", "Beijiang.Server.dll", "--quiet"]

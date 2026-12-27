FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /code
COPY . .
# Só saves sintéticos: se a leitura quebrar, a imagem não é criada.
RUN dotnet run -c Release --project tests/PKServer.Checks
RUN dotnet publish src/PKServer.Web -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
ENV ASPNETCORE_HTTP_PORTS=8080 PKSERVER_SAVES=/saves DOTNET_EnableDiagnostics=0
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "PKServer.Web.dll"]

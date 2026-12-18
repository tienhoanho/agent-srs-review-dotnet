# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/SrsReview.Api -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:5080 \
    AGENT_CARD_FILE=cards/agent-card-gateway.yaml
USER app
EXPOSE 5080
ENTRYPOINT ["./srs-review-agent"]

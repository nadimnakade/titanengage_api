FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY src/TitanEngage.Ocr.Api/TitanEngage.Ocr.Api.csproj src/TitanEngage.Ocr.Api/
RUN dotnet restore src/TitanEngage.Ocr.Api/TitanEngage.Ocr.Api.csproj
COPY src/ src/
COPY python/ python/
RUN dotnet publish src/TitanEngage.Ocr.Api/TitanEngage.Ocr.Api.csproj -c Release --no-restore -o /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
USER root
RUN apt-get update && apt-get install -y --no-install-recommends \
    python3 python3-venv libgl1 libglib2.0-0t64 libgomp1 \
    && rm -rf /var/lib/apt/lists/*
RUN python3 -m venv /opt/venv
ENV PATH="/opt/venv/bin:$PATH" \
    PythonOcr__ExecutablePath="/opt/venv/bin/python" \
    HOME="/home/app" \
    PADDLE_PDX_DISABLE_MODEL_SOURCE_CHECK="True" \
    OMP_NUM_THREADS="2" \
    PYTHONUTF8="1"
COPY python/requirements.txt /tmp/requirements.txt
RUN pip install --no-cache-dir -r /tmp/requirements.txt
COPY python/paddle_backend.py python/preload_models.py /tmp/preload/
RUN python /tmp/preload/preload_models.py && chown -R app:app /home/app
WORKDIR /app
COPY --from=build /publish/ ./
COPY scripts/start-render.sh /app/start-render.sh
RUN chmod +x /app/start-render.sh
USER app
EXPOSE 10000
ENTRYPOINT ["/app/start-render.sh"]

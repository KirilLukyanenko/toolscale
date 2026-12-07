FROM python:3.13-slim
WORKDIR /twin
COPY requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt
COPY twin ./twin
COPY data ./data
COPY tests ./tests
RUN useradd --uid 1000 --create-home twin
USER twin
ENTRYPOINT ["python", "-m", "twin.run"]

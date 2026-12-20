FROM python:3.12-alpine
WORKDIR /srv/app
COPY . .
RUN pip install --no-cache-dir .
CMD ["python", "-m", "signer"]

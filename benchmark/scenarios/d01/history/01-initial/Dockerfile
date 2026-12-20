FROM python:3.12-bookworm
WORKDIR /srv/app
COPY . .
RUN pip install --no-cache-dir .
CMD ["python", "-m", "signer"]

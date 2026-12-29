import httpx

# One client keeps connections open between requests.
CLIENT = httpx.Client(timeout=5)

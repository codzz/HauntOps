# Run the demo in GitHub Codespaces

[![Open in GitHub Codespaces](https://github.com/codespaces/badge.svg)](https://codespaces.new/codzz/HauntOps?quickstart=1)

The button starts the demo stack in a cloud machine that GitHub runs for you. Nothing is installed on your computer.

## What it costs

Codespaces is billed to the GitHub account that starts it. Personal accounts on the Free plan get 120 core-hours and 15 GB of storage a month at no charge. HauntOps needs the 4-core machine, so that is about 30 hours of running time a month. GitHub emails you at 75%, 90% and 100% of the free allowance. See [GitHub's Codespaces billing page](https://docs.github.com/en/billing/concepts/product-billing/github-codespaces).

A codespace stops after it has been idle for 30 minutes (you can change this in your GitHub settings). Stop or delete it from [github.com/codespaces](https://github.com/codespaces) when you are done.

## Start it

1. Click the button above and then **Create codespace**. Keep the 4-core machine type.
2. Wait for the terminal to print `HauntOps is running at https://...`. The first start builds four images, starts five containers and takes about ten minutes. Later starts of the same codespace take a minute or two.
3. The address opens in your browser. Click **Explore the demo** on the sign-in page.

Then follow the steps in [Try it in five minutes](../README.md#try-it-in-five-minutes) from step 2.

## Share the link

The address looks like `https://<codespace-name>-3000.app.github.dev`. Only you can open it at first: GitHub asks anyone else to sign in as you.

To let others open it:

1. Open the **Ports** tab in the codespace.
2. Right-click port **3000 (HauntOps)** and choose **Port Visibility > Public**.

The link then works for anyone, without a GitHub account, **while the codespace is running**. When the codespace stops, the link stops working. Starting the same codespace again brings the same link back. A new codespace gets a new link.

What people can do with a public link: they sign in as the demo user, with no password. The demo user owns the demo projects, so visitors can start investigations, propose actions, change those projects' settings and connect integrations to them. They are not administrators. Everything they see is labelled DEMO DATA, and no AI model is configured, so nothing they do costs you model fees. Set the port back to **Private**, or stop the codespace, when you no longer want to share it.

## Something went wrong

- **The build stops with an out-of-memory error:** the codespace was created on the 2-core machine. Delete it and create a new one with the 4-core machine type.
- **The address shows "502 Bad Gateway":** the stack is still starting. Wait for the line `HauntOps is running at` in the terminal.
- **To start the stack again by hand:** run `bash .devcontainer/start.sh` in the codespace terminal.

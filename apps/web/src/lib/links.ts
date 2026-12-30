/** The project's public repository. Links to it are plain addresses: nothing about this installation is added to them. */
export const REPOSITORY_URL = "https://github.com/codzz/HauntOps";
export const ISSUES_URL = `${REPOSITORY_URL}/issues`;

/** For links that leave HauntOps: a new tab that cannot reach back and is not told which address it came from. */
export const EXTERNAL_LINK = { target: "_blank", rel: "noopener noreferrer" } as const;

export interface Answer { status: number; statusText: string; items: string[] }
export type Call = (userId: string) => Promise<Answer>;

export async function recommendationsFor(call: Call, userId: string): Promise<string[]> {
  for (;;) {
    const answer = await call(userId);
    if (answer.status === 200) return answer.items;
    console.error(new Error(`recommendations answered ${answer.status} ${answer.statusText}`));
  }
}

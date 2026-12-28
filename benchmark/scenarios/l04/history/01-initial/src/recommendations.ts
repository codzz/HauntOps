export interface Answer { status: number; statusText: string; items: string[] }
export type Call = (userId: string) => Promise<Answer>;

export async function recommendationsFor(call: Call, userId: string): Promise<string[]> {
  const answer = await call(userId);
  if (answer.status !== 200) return [];
  return answer.items;
}

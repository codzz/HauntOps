def badge(points: int) -> str:
    return "gold" if points >= 1000 else "silver" if points >= 500 else "member"

def clamp_page_size(size: int) -> int:
    return max(1, min(size, 100))

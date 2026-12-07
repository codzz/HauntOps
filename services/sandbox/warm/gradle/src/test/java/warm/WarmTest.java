package warm;

import static org.junit.jupiter.api.Assertions.assertEquals;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;

class WarmTest {
    @Test void runs() { assertEquals(2, 1 + 1); }
    @ParameterizedTest @ValueSource(ints = {1, 2}) void params(int n) { assertEquals(n, n); }
}

from signer.sign import sign


def test_signatures_are_stable():
    assert sign(b"k", b"p") == sign(b"k", b"p")


def test_different_payloads_differ():
    assert sign(b"k", b"a") != sign(b"k", b"b")

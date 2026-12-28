import pytest

from notify import mailer
from notify.signup import check_address


def test_mail_goes_to_the_recipient(monkeypatch):
    sent = []

    class FakeSmtp:
        def __init__(self, host, port, timeout):
            pass

        def __enter__(self):
            return self

        def __exit__(self, *_):
            return None

        def sendmail(self, sender, to, body):
            sent.append(to)

    monkeypatch.setattr(mailer.smtplib, "SMTP", FakeSmtp)
    mailer.send_mail("mail.test", "shop@example.test", "a@example.test", "Hello")
    assert sent == [["a@example.test"]]


def test_an_address_without_an_at_sign_is_rejected():
    with pytest.raises(ValueError):
        check_address("nobody")

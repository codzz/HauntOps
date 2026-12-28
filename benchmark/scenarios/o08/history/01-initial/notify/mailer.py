import smtplib


def send_mail(host: str, sender: str, to: str, body: str) -> None:
    with smtplib.SMTP(host, 25, timeout=10) as smtp:
        smtp.sendmail(sender, [to], body)

# Развёртывание BIM Каталога на локальном сервере компании

Инструкция рассчитана на чистый сервер Ubuntu 24.04 LTS или Ubuntu 22.04 LTS с доступом в локальную сеть. Приложение запускается в Docker Compose. PostgreSQL работает в отдельном контейнере и наружу не публикуется.

## 1. Требования к серверу

Рекомендуется:

- 4 vCPU;
- 8 ГБ RAM;
- 50 ГБ свободного места для начала работы;
- статический внутренний IP;
- DNS-имя, например `bim-server.company.local`;
- доступ сервера к Docker Hub или внутреннему registry;
- доступ рабочих станций к TCP-порту `8000`.

Для большой библиотеки семейства заранее увеличьте диск. Файлы `.rfa` и PostgreSQL хранятся в Docker volumes.

## 2. Установка Docker

Подключитесь к серверу по SSH под пользователем с `sudo`.

```bash
sudo apt update
sudo apt install -y ca-certificates curl
sudo install -m 0755 -d /etc/apt/keyrings
sudo curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
sudo chmod a+r /etc/apt/keyrings/docker.asc
```

Добавьте официальный репозиторий Docker:

```bash
echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/ubuntu $(. /etc/os-release && echo \"$VERSION_CODENAME\") stable" | sudo tee /etc/apt/sources.list.d/docker.list > /dev/null
```

Установите Docker Engine и Compose plugin:

```bash
sudo apt update
sudo apt install -y docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
sudo systemctl enable --now docker
```

Проверьте установку:

```bash
sudo docker run --rm hello-world
docker compose version
```

Чтобы работать с Docker без `sudo`, добавьте своего пользователя в группу Docker и заново войдите по SSH:

```bash
sudo usermod -aG docker "$USER"
```

Группа Docker даёт пользователю права уровня root. Используйте её только для доверенных администраторов сервера. Официальная документация Docker описывает этот режим и альтернативный rootless mode. [Docker Engine на Ubuntu](https://docs.docker.com/engine/install/ubuntu/) · [Post-installation Docker](https://docs.docker.com/engine/install/linux-postinstall)

## 3. Размещение проекта

Создайте каталог приложения:

```bash
sudo mkdir -p /opt/bim-catalog
sudo chown "$USER":"$USER" /opt/bim-catalog
cd /opt/bim-catalog
```

Передайте проект на сервер с рабочего компьютера:

```bash
scp -r /Users/leonidpirogov/Desktop/code/CHATg/. user@SERVER_IP:/opt/bim-catalog/
```

Если проект хранится в Git, используйте свой корпоративный Git-сервер:

```bash
git clone CORPORATE_REPOSITORY_URL /opt/bim-catalog
cd /opt/bim-catalog
```

На сервере должны присутствовать как минимум:

```text
app.py
compose.yaml
Dockerfile
requirements.txt
templates/
static/
```

## 4. Настройка секретов

Создайте `.env` на сервере:

```bash
cd /opt/bim-catalog
cp .env.example .env
chmod 600 .env
```

Сгенерируйте секреты:

```bash
python3 - <<'PY'
import secrets
from pathlib import Path
path = Path('.env')
values = {
    'BIM_SECRET_KEY': secrets.token_urlsafe(48),
    'BIM_ADMIN_PASSWORD': secrets.token_urlsafe(20),
    'BIM_EDITOR_PASSWORD': secrets.token_urlsafe(20),
    'BIM_VIEWER_PASSWORD': secrets.token_urlsafe(20),
    'BIM_API_TOKEN': secrets.token_urlsafe(32),
    'POSTGRES_PASSWORD': secrets.token_urlsafe(32),
}
lines = path.read_text().splitlines()
for key, value in values.items():
    lines = [line for line in lines if not line.startswith(key + '=')]
    lines.append(f'{key}={value}')
path.write_text('\n'.join(lines) + '\n')
print('Секреты записаны в .env')
print('Сохраните BIM_ADMIN_PASSWORD в защищённом месте администратора.')
PY
```

Проверьте `.env` и измените внутренние параметры PostgreSQL при необходимости:

```text
POSTGRES_DB=bim_catalog
POSTGRES_USER=bim_catalog
```

Файл `.env` не передавайте в Git и не отправляйте в чаты.

## 5. Первый запуск

```bash
cd /opt/bim-catalog
docker compose up -d --build
docker compose ps
```

Ожидаемое состояние:

```text
postgres       healthy
bim-catalog    running
```

Проверьте приложение на самом сервере:

```bash
curl http://127.0.0.1:8000/healthz
```

Ожидаемый ответ:

```json
{"status":"ok"}
```

Веб-интерфейс будет доступен по адресу:

```text
http://SERVER_IP:8000/
```

Администратор входит через `/login`. Начальный пароль находится в `.env` в переменной `BIM_ADMIN_PASSWORD`.

## 6. Доступ из локальной сети

Узнайте IP-адрес сервера:

```bash
hostname -I
```

На рабочем ПК откройте:

```text
http://SERVER_IP:8000/
```

Для Revit add-in в `BimCatalog.Revit.json` укажите:

```json
{
  "baseUrl": "http://SERVER_IP:8000/",
  "apiToken": ""
}
```

Пустой `apiToken` включает персональный вход пользователя в add-in.

Лучше использовать внутреннее DNS-имя:

```json
{
  "baseUrl": "http://bim-server.company.local:8000/",
  "apiToken": ""
}
```

## 7. Firewall

Если сервер использует UFW и Docker-публикация порта не ограничена сетевыми правилами, разрешите порт только из корпоративной подсети. Пример для сети `192.168.10.0/24`:

```bash
sudo ufw allow from 192.168.10.0/24 to any port 8000 proto tcp
sudo ufw status
```

Docker предупреждает, что опубликованные контейнерные порты могут обходить обычные правила UFW. Проверьте правила на тестовом рабочем ПК и ограничьте доступ на уровне сети или reverse proxy. [Docker install notes](https://docs.docker.com/engine/install/ubuntu/)

## 8. HTTPS для рабочей эксплуатации

Для первого внутреннего запуска можно использовать HTTP внутри защищённой сети. Для рабочей эксплуатации рекомендуется поставить reverse proxy с HTTPS перед FastAPI:

```text
Рабочие станции → HTTPS reverse proxy → bim-catalog:8000
                                      └→ postgres
```

В этом случае в `.env` задайте:

```text
BIM_SECURE_COOKIE=1
```

В конфигурации Revit add-in укажите `https://` адрес с внутренним сертификатом.

## 9. Резервное копирование

Проверьте имена volumes:

```bash
docker volume ls
```

Создайте каталог для дампов:

```bash
mkdir -p /opt/bim-catalog/backups
```

Остановите приложение на время копирования и создайте дамп PostgreSQL.

```bash
cd /opt/bim-catalog
docker compose stop bim-catalog
docker compose exec -T postgres sh -lc 'pg_dump -U "$POSTGRES_USER" "$POSTGRES_DB"' > backups/bim_catalog_$(date +%F).sql
```

До запуска приложения сохраните весь каталог `/app/data` из volume приложения или папку `BIM_LIBRARY_PATH`, включая вложения. Затем выполните `docker compose start bim-catalog`. Восстанавливайте дамп и файлы из одной копии. Настройка папки и перенос старых RFA описаны в [README](README.md#файловая-библиотека).

Не выполняйте:

```bash
docker compose down -v
```

Эта команда удалит volumes базы и файлового хранилища.

## 10. Обновление приложения

Сделайте резервную копию PostgreSQL и volumes, затем передайте новую версию файлов в `/opt/bim-catalog`:

```bash
cd /opt/bim-catalog
docker compose up -d --build
docker compose ps
docker compose logs --tail=100 bim-catalog
```

Обычное обновление не удаляет volumes. После обновления проверьте `/healthz`, вход администратора, каталог, заявки и подключение Revit add-in.

## 11. Диагностика

Логи приложения:

```bash
docker compose logs -f bim-catalog
```

Логи PostgreSQL:

```bash
docker compose logs -f postgres
```

Состояние контейнеров:

```bash
docker compose ps
```

Проверка занятых портов:

```bash
sudo ss -ltnp | grep 8000
```

Если рабочий ПК не открывает каталог, проверьте по порядку:

1. сервер подключён к локальной сети;
2. используется правильный IP или DNS;
3. контейнер `bim-catalog` запущен;
4. endpoint `/healthz` отвечает на сервере;
5. TCP-порт `8000` разрешён между подсетями;
6. Revit add-in использует адрес сервера, а не `localhost`.

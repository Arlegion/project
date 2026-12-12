
CREATE TABLE users (
    id BIGSERIAL PRIMARY KEY,
    login VARCHAR(50) NOT NULL UNIQUE,
    name VARCHAR(100) NOT NULL,
    password_hash VARCHAR(255) NOT NULL,
   phone_number VARCHAR(20) not null unique,
    birth_date DATE
);


CREATE TABLE professions (
    id BIGSERIAL PRIMARY KEY,
    title VARCHAR(100) NOT NULL
);


alter table users  ALTER COLUMN email set not null ;
CREATE TABLE employees (
    id BIGSERIAL PRIMARY KEY,
    profession_id BIGINT REFERENCES professions(id) ON DELETE SET NULL,
    login VARCHAR(50) NOT NULL UNIQUE,
    name VARCHAR(100) NOT NULL,
    password_hash VARCHAR(255) NOT NULL,
    photo_id BIGINT REFERENCES phot(id) ON DELETE SET NULL 
);

CREATE TABLE phot (
    id BIGSERIAL PRIMARY KEY,
   	name VARCHAR,
   	way VARCHAR(255) NOT NULL
);

CREATE TABLE services (
    id BIGSERIAL PRIMARY KEY,
    profession_id BIGINT REFERENCES professions(id) ON DELETE SET NULL,
    name VARCHAR(150) NOT NULL,
    description TEXT,
    price NUMERIC(10, 2) NOT NULL CHECK (price >= 0)
);


CREATE TABLE discounts (
    id BIGSERIAL PRIMARY KEY,
    name VARCHAR(100) NOT NULL,
    percent NUMERIC(5, 2) NOT NULL CHECK (percent >= 0 AND percent <= 100),
    conditions TEXT
);

SELECT * FROM orders;
CREATE TABLE orders (
    id BIGSERIAL PRIMARY KEY,
    user_id BIGINT REFERENCES users(id) ON DELETE CASCADE,
    employee_id BIGINT REFERENCES employees(id) ON DELETE SET NULL,
    discount_id BIGINT REFERENCES discounts(id) ON DELETE SET NULL,
    appointment_date TIMESTAMP NOT NULL,
    total_price NUMERIC(10, 2) DEFAULT 0.00
    
);
DROP TABLE IF EXISTS orders CASCADE;

create table order_details (
    id BIGSERIAL primary key,
    order_id BIGINT not null references orders(id) on
delete
	cascade,
	service_id BIGINT not null references services(id) on
	delete
		restrict,
		price_with_discount numeric(10, 2) not null check (price_with_discount >= 0)
);
	insert into employees (ID,name,login,password_hash,profession_id) values (3,'Аня','ann','Anwertu_124t5',2);
	insert into professions  (ID,title) values (3,'Администратор');
	insert into professions  (ID,title) values (2,'колорист');
	insert into orders  (ID,user_id,employee_id,discount_id,appointment_date,total_price) values (2,);
	INSERT INTO services (profession_id, name, description, price) VALUES
	(1, 'Мужская стрижка', 'Классическая или современная стрижка, мытье головы и укладка', 35.00),
	(1, 'Женская стрижка', 'Консультация, стрижка любой сложности и сушка по форме', 50.00),
	(1, 'Детская стрижка', 'Стрижка для детей до 12 лет', 25.00),
	(1, 'Окрашивание в один тон', 'Окрашивание всей длины волос профессиональным красителем', 90.00),
	(1, 'Сложное окрашивание', 'Техники Airtouch, Шатуш, Балаяж с мелированием и тонированием', 180.00),
	(1, 'Тонирование волос', 'Освежение цвета и придавание блеска после обесцвечивания', 60.00),
	(1, 'Укладка повседневная', 'Сушка феном с использованием брашинга и стайлинговых средств', 30.00),
	(1, 'Вечерняя прическа', 'Сложная укладка, собранная прическа или локоны для мероприятия', 70.00),
	(1, 'Уход за волосами (СПА)', 'Глубокое восстановление и питание поврежденных волос', 45.00),
	(1, 'Оформление и стрижка челки', 'Коррекция формы челки без изменения основной длины', 15.00);
	
	INSERT INTO orders (user_id, employee_id, discount_id, appointment_date, total_price) VALUES
	
	
	(5, 10, 1, '2024-02-02 12:00:00', NULL),
	(6, 6, 2, '2024-02-05 15:00:00', NULL),
	(7, 7, 3, '2024-02-14 18:00:00', NULL),
	(1, 10, 4, '2024-02-22 11:30:00', NULL),
	
	(2, 8, 5, '2024-03-03 13:00:00', NULL),
	(3, 9, 6, '2024-03-10 17:00:00', NULL),
	(8, 6, 1, '2024-03-15 10:30:00', NULL),
	(9, 7, 2, '2024-03-21 16:00:00', NULL),
	
	
	(4, 8, 3, '2024-04-02 12:00:00', NULL),
	(5, 6, 4, '2024-04-11 14:30:00', NULL),
	(10, 10, 5, '2024-04-18 11:00:00', NULL),
	(11, 7, 6, '2024-04-25 15:00:00', NULL),
	
	
	(1, 6, 1, '2024-05-04 10:00:00', NULL),
	(6, 9, 2, '2024-05-12 16:00:00', NULL),
	(7, 10, 3, '2024-05-19 13:30:00', NULL),
	(2, 8, 4, '2024-05-28 17:30:00', NULL),
	
	
	(3, 7, 5, '2024-06-05 11:00:00', NULL),
	(8, 10, 6, '2024-06-14 14:00:00', NULL),
	(9, 6, 1, '2024-06-20 18:00:00', NULL),
	
	
	(4, 9, 2, '2024-07-02 15:00:00', NULL),
	(5, 8, 3, '2024-07-10 12:30:00', NULL),
	(10, 6, 4, '2024-07-22 16:00:00', NULL),
	
	
	(1, 10, 5, '2024-08-01 10:00:00', NULL),
	(11, 7, 6, '2024-08-15 14:00:00', NULL),
	
	
	(6, 8, 1, '2024-09-03 11:30:00', NULL),
	(7, 9, 2, '2024-09-18 16:30:00', NULL);
	
	
	INSERT INTO discounts (name, percent, conditions) VALUES
	('Скидка именинника', 15, 'Действует в день рождения и 3 дня после'),
	('Студенческая скидка', 10, 'При предъявлении студенческого билета с пн по чт'),
	('Первый визит', 15, 'Предоставляется новым клиентам при первом посещении'),
	('Семейная скидка', 20, 'При записи двух и более членов семьи одновременно'),
	('Утренний визит', 10, 'Действует на записи по будням с 9:00 до 12:00');
	INSERT INTO order_details  (order_id, service_id, price_with_discount) VALUES
	(5, 2, 35.00),
	(6, 2, 35.00),   
	(7, 3, 50.00),   
	(8, 5, 90.00),   
	(9, 6, 180.00), 
	(10, 2, 35.00),   
	
	
	(11, 8, 27.00),   
	(12, 10, 40.50),  
	(13, 2, 31.50),   
	(14, 5, 81.00),   
	(15, 7, 54.00),  
	(16, 2, 31.50),  
	(17, 9, 63.00),  
	
	
	(18, 6, 153.00), 
	(19, 2, 29.75),  
	(20, 4, 21.25),  
	(21, 3, 42.50),  
	(22, 2, 29.75),  
	(23, 7, 51.00),  
	
	
	(24, 11, 12.00), 
	(25, 5, 72.00),  
	(26, 3, 40.00),  
	(27, 2, 28.00),  
	(28, 10, 36.00), 
	(29, 6, 144.00), 
	(30, 5, 72.00);  
	
			INSERT INTO discounts (name, percent) 
		VALUES ('Некорректная скидка', 80.00); 
DELETE FROM professions WHERE id = 1;
SELECT * FROM employees WHERE profession_id IS NULL;
	INSERT INTO users  (login,name,password_hash,phone_number,birth_date) 
VALUES ('oleg','oleg','test_tyrd','+375291678989','1972-08-01'); 
INSERT INTO professions  (id,title) 
		VALUES (1,'барбер'); 
DELETE FROM users WHERE id = 1;
SELECT * FROM orders WHERE user_id = 1;
SELECT * FROM orders WHERE order_id IN (SELECT id FROM orders WHERE user_id = 1);

with r1 as (
select count(login)as c1 from users),

r2 as (select count(distinct login) as c2 from users)

select r1.c1 - r2.c2 as res from r1, r2;

with r1 as (
select count(email )as c1 from users),

r2 as (select count(distinct email) as c2 from users)

select r1.c1 - r2.c2 as res from r1, r2;
SELECT * FROM users;
-- Скрытие услуг от клиентов (приложение добавляет колонку само при запуске)
ALTER TABLE services ADD COLUMN IF NOT EXISTS is_hidden boolean NOT NULL DEFAULT false;

# Encrypting data with a password, signing it, and keeping a private key in an encrypted file.
require "openssl"

# AES in GCM mode also notices when somebody changed the data. The key comes from the password, so the salt has to be kept, too.
def encrypt(text, password)
  cipher = OpenSSL::Cipher.new("aes-256-gcm").encrypt
  salt = OpenSSL::Random.random_bytes(16)
  cipher.key = OpenSSL::KDF.scrypt(password, salt:, N: 2**14, r: 8, p: 1, length: cipher.key_len)
  iv = cipher.random_iv
  cipher.auth_data = ""
  [salt, iv, cipher.update(text) + cipher.final, cipher.auth_tag]
end

def decrypt((salt, iv, text, tag), password)
  cipher = OpenSSL::Cipher.new("aes-256-gcm").decrypt
  cipher.key = OpenSSL::KDF.scrypt(password, salt:, N: 2**14, r: 8, p: 1, length: cipher.key_len)
  cipher.iv = iv
  cipher.auth_tag = tag
  cipher.auth_data = ""
  cipher.update(text) + cipher.final
end

secret = encrypt("Meet me at noon", "correct horse")
puts decrypt(secret, "correct horse")
begin
  decrypt(secret, "wrong horse")
rescue OpenSSL::Cipher::CipherError => e
  puts "wrong password: #{e.class}"
end

# a key pair: the private key signs, and everybody who has the public key can check
key = OpenSSL::PKey::EC.generate("prime256v1")
signature = key.sign("SHA256", "a contract")
public_key = OpenSSL::PKey.read(key.public_to_pem)
puts "signed: #{public_key.verify("SHA256", signature, "a contract")}, changed: #{public_key.verify("SHA256", signature, "another contract")}"

pem = key.private_to_pem("aes-256-cbc", "correct horse")
puts pem.lines.first
puts OpenSSL::PKey.read(pem, "correct horse").to_der == key.to_der

puts OpenSSL::Digest.hexdigest("SHA3-256", "Ruby")
